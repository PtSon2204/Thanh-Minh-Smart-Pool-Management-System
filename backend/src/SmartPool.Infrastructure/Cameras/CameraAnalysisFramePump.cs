using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;
using SmartPool.Application.Interfaces.Services;

namespace SmartPool.Infrastructure.Cameras;

// Decode the shared RTSP stream continuously. Inference reads only the newest JPEG;
// it never waits for the next keyframe or spawns FFmpeg once per observation.
internal sealed class CameraAnalysisFramePump : IAsyncDisposable
{
    private const int InputCapacity = 32;
    private const int MaximumQueuedBytes = 4 * 1024 * 1024;
    private const int MaximumPendingFrames = 128;
    private const int DecoderReadBufferBytes = 16 * 1024;
    private const int MaximumJpegBytes = 4 * 1024 * 1024;
    private const int ProcessCleanupTimeoutSeconds = 3;
    private const int OutputCleanupTimeoutSeconds = 2;

    private readonly Channel<(CameraEncodedFrame Frame, DateTimeOffset Time)> input =
        Channel.CreateBounded<(CameraEncodedFrame, DateTimeOffset)>(InputCapacity);
    private readonly CancellationTokenSource stop = new();
    private readonly IDisposable subscription;
    private readonly Task run;
    private CameraCapturedFrame? latest;
    private long queuedBytes;
    private CameraProcessOutput? stdout, stderr;
    private CameraProcessInput? stdin;
    public bool Failed => stop.IsCancellationRequested || run.IsCompleted;
    public string? Failure { get; private set; }
    public CameraCapturedFrame? Latest => Volatile.Read(ref latest);

    public CameraAnalysisFramePump(CameraService cameras, Guid id, CameraOptions options)
    {
        subscription = cameras.Subscribe(id, Offer, continuousDecoder: true);
        run = Task.Run(() => RunAsync(options, cameras, id));
    }

    private void Offer(CameraEncodedFrame frame)
    {
        if (stop.IsCancellationRequested) return;
        if (Interlocked.Add(ref queuedBytes, frame.Data.Length) > MaximumQueuedBytes ||
            !input.Writer.TryWrite((frame, frame.CapturedAt ?? DateTimeOffset.UtcNow)))
        {
            Failure = "InputBacklog";
            Interlocked.Add(ref queuedBytes, -frame.Data.Length);
            // Dropping arbitrary P frames corrupts decoding. Restart at a fresh keyframe instead.
            stop.Cancel();
        }
    }

    private async Task RunAsync(CameraOptions options, CameraService cameras, Guid id)
    {
        Process? process = null;
        Task output = Task.CompletedTask;
        Task errors = Task.CompletedTask;
        var pendingFrames = new ConcurrentQueue<(DateTimeOffset Time, uint RtpTimestamp)>();

        try
        {
            await foreach (var item in input.Reader.ReadAllAsync(stop.Token))
            {
                Interlocked.Add(ref queuedBytes, -item.Frame.Data.Length);
                if (process is null)
                {
                    if (!item.Frame.IsKeyFrame) continue;
                    (process, output, errors) = StartDecoder(options, item.Frame, pendingFrames, cameras, id);
                }

                EnsureDecoderIsHealthy(process, output, pendingFrames);
                pendingFrames.Enqueue((item.Time, item.Frame.RtpTimestamp));
                await WriteFrameAsync(item.Frame.Data, stop.Token);
            }
        }
        catch (Exception exception) when (!stop.IsCancellationRequested)
        {
            Failure ??= exception.GetType().Name;
        }
        finally
        {
            await CleanupAsync(process, output, errors);
        }
    }

    private (Process Process, Task Output, Task Errors) StartDecoder(
        CameraOptions options,
        CameraEncodedFrame firstFrame,
        ConcurrentQueue<(DateTimeOffset Time, uint RtpTimestamp)> pendingFrames,
        CameraService cameras,
        Guid id)
    {
        var startInfo = CreateDecoderStartInfo(options, firstFrame.Format);
        var process = Process.Start(startInfo) ?? throw new IOException("Camera analysis decoder unavailable.");
        stdin = new CameraProcessInput(process.StandardInput.BaseStream, stop.Token);
        stdout = new CameraProcessOutput(process.StandardOutput.BaseStream, stop.Token);
        stderr = new CameraProcessOutput(process.StandardError.BaseStream, stop.Token);
        var errors = WatchErrorsAsync(new StreamReader(stderr.Stream));
        var output = ReadJpegsAsync(stdout.Stream, jpeg => PublishDecodedFrame(jpeg, pendingFrames, cameras, id), stop.Token);
        return (process, output, errors);
    }

    private ProcessStartInfo CreateDecoderStartInfo(CameraOptions options, string format)
    {
        var width = Math.Clamp(options.AnalysisMaxWidth, 32, 3840);
        var height = Math.Clamp(options.AnalysisMaxHeight, 32, 2160);
        // Không upscale nguồn thấp hoặc làm méo tỷ lệ; model tự resize tensor riêng.
        var scale = $"scale=w='min({width},iw)':h='min({height},ih)':force_original_aspect_ratio=decrease:force_divisible_by=2";
        var startInfo = new ProcessStartInfo(options.FfmpegPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        // Giữ AVIO buffering vì chế độ trực tiếp có thể làm mất header H.264 trên FFmpeg cũ.
        foreach (var argument in new[]
        {
            "-hide_banner", "-loglevel", "error", "-nostdin", "-xerror", "-err_detect", "explode",
            "-protocol_whitelist", "pipe", "-blocksize", "4096", "-analyzeduration", "1",
            "-probesize", "32", "-fpsprobesize", "0", "-threads", Math.Clamp(options.AnalysisDecoderThreads, 1, 2).ToString(), "-filter_threads", "1",
            "-flags", "low_delay", "-f", format, "-i", "pipe:0", "-an", "-vf", scale,
            "-fps_mode", "passthrough", "-c:v", "mjpeg", "-q:v",
            Math.Clamp(options.AnalysisJpegQscale, 2, 31).ToString(), "-threads", "1",
            "-flush_packets", "1", "-f", "image2pipe", "pipe:1"
        })
        {
            startInfo.ArgumentList.Add(argument);
        }

        return startInfo;
    }

    private void PublishDecodedFrame(
        byte[] jpeg,
        ConcurrentQueue<(DateTimeOffset Time, uint RtpTimestamp)> pendingFrames,
        CameraService cameras,
        Guid id)
    {
        if (stop.IsCancellationRequested) return;
        if (!pendingFrames.TryDequeue(out var observed))
        {
            Failure = "FrameAlignment";
            throw new IOException("Camera decoder lost frame alignment.");
        }

        // Timestamp thuộc frame đầu vào, không thuộc thời điểm inference hoàn tất.
        Volatile.Write(ref latest, new CameraCapturedFrame(
            jpeg, observed.Time, Guid.NewGuid().ToString("N"), observed.RtpTimestamp));
        // Dùng chung decoder liên tục cho preview/health, tránh tạo FFmpeg mới mỗi 2 giây.
        cameras.UpdateDecodedFrame(id, jpeg, observed.Time);
    }

    private void EnsureDecoderIsHealthy(
        Process process,
        Task output,
        ConcurrentQueue<(DateTimeOffset Time, uint RtpTimestamp)> pendingFrames)
    {
        if (!process.HasExited && !output.IsCompleted && pendingFrames.Count < MaximumPendingFrames) return;

        Failure ??= process.HasExited
            ? $"DecoderExit:{process.ExitCode}"
            : output.IsCompleted
                ? $"JpegOutputStopped:{output.Exception?.GetBaseException().GetType().Name ?? "EOF"}"
                : "PendingBacklog";
        throw new IOException("Camera analysis decoder stalled.");
    }

    private async Task WriteFrameAsync(byte[] data, CancellationToken cancellationToken)
    {
        await stdin!.WriteAsync(data, cancellationToken);
    }

    private async Task CleanupAsync(Process? process, Task output, Task errors)
    {
        subscription.Dispose();
        stop.Cancel();
        Volatile.Write(ref latest, null);
        if (process is null) return;

        try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { }
        try
        {
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(ProcessCleanupTimeoutSeconds));
            await Task.WhenAll(output, errors).WaitAsync(TimeSpan.FromSeconds(OutputCleanupTimeoutSeconds));
        }
        catch (Exception) { }
        if (stdout != null) await stdout.DisposeAsync();
        if (stderr != null) await stderr.DisposeAsync();
        if (stdin != null) await stdin.DisposeAsync();
        process.Dispose();
    }

    private static async Task ReadJpegsAsync(Stream stream, Action<byte[]> emit, CancellationToken ct)
    {
        var buffer = new byte[DecoderReadBufferBytes];
        using var frame = new MemoryStream();
        var startMarker = new byte[] { 0xff, 0xd8 };
        var endMarker = new byte[] { 0xff, 0xd9 };
        int count;
        var hasStartedFrame = false;
        var carriesTrailingMarkerByte = false;//kết thúc bằng ff
        while ((count = await stream.ReadAsync(buffer, ct)) > 0)
        {
            var offset = 0;//offset: chỉ số hiện tại trong buffer, bắt đầu từ 0 và được tăng lên khi đọc dữ liệu từ buffer
            if (!hasStartedFrame && carriesTrailingMarkerByte && buffer[0] == 0xd8)
            {
                frame.WriteByte(0xff);
                hasStartedFrame = true;
                carriesTrailingMarkerByte = false;
            }
            while (offset < count)
            {
                if (!hasStartedFrame)
                {
                    var start = buffer.AsSpan(offset, count - offset).IndexOf(startMarker);//aspan(start, length)
                    if (start < 0) { carriesTrailingMarkerByte = buffer[count - 1] == 0xff; break; }
                    offset += start;
                    hasStartedFrame = true;
                    carriesTrailingMarkerByte = false;
                }
                if (carriesTrailingMarkerByte && buffer[offset] == 0xd9)
                {
                    if (frame.Length >= MaximumJpegBytes) throw new IOException("Decoded camera frame exceeds limit.");
                    frame.WriteByte(0xd9);
                    offset++;
                    emit(frame.ToArray());
                    frame.SetLength(0);
                    hasStartedFrame = false;
                    carriesTrailingMarkerByte = false;
                    continue;
                }
                var end = buffer.AsSpan(offset, count - offset).IndexOf(endMarker);
                var bytesToCopy = end < 0 ? count - offset : end + 2;
                if (frame.Length + bytesToCopy > MaximumJpegBytes) throw new IOException("Decoded camera frame exceeds limit.");
                // Copy JPEG payload in blocks; avoid millions of WriteByte calls for 720p video.
                frame.Write(buffer, offset, bytesToCopy);
                offset += bytesToCopy;
                carriesTrailingMarkerByte = buffer[offset - 1] == 0xff;
                if (end < 0) break;
                emit(frame.ToArray());
                frame.SetLength(0);
                hasStartedFrame = false;
                carriesTrailingMarkerByte = false;
            }
        }
    }

    private async Task WatchErrorsAsync(StreamReader reader)
    {
        // A decoder may silently skip the bad picture and keep emitting JPEGs.
        // That would shift every subsequent FIFO timestamp. Stop immediately on
        // error-level diagnostics; never log their contents or reuse this pump.
        while (await reader.ReadLineAsync(stop.Token) is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            Failure = "DecodeError";
            Volatile.Write(ref latest, null);//ghi đè giá trị của latest bằng null, đảm bảo rằng các luồng khác sẽ thấy giá trị mới nhất là null và không sử dụng khung hình đã giải mã trước đó
            stop.Cancel();
            return;
        }
    }

    public async ValueTask DisposeAsync()
    {
        subscription.Dispose(); stop.Cancel(); input.Writer.TryComplete();
        try { await run.WaitAsync(TimeSpan.FromSeconds(5)); } catch (Exception) { }
    }
}
