using System.Collections.Concurrent;
using System.Diagnostics;
using SIPSorcery.Net;
using SmartPool.Application.Interfaces.Services;

namespace SmartPool.Infrastructure.Cameras;

// Shared H.264 playback for sources that cannot pass through (for example H.265).
// Reuses the continuous JPEG decoder used by AI, but never waits for inference.
internal sealed class CameraDecodedVideoSource : IWebRtcVideoSource
{
    private static readonly TimeSpan MaximumFrameAge = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan MaximumEncoderAge = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(1);
    private const int MaximumPendingFrames = 12;
    private readonly CancellationTokenSource stop = new();
    private readonly Task run;
    public bool Failed => run.IsCompleted;
    public string? FailureReason { get; private set; }
    public bool Transcoding => true;
    public event Action<byte[], bool, uint, uint?>? Frame;

    public CameraDecodedVideoSource(ICameraFrameSource frames, Guid id, CameraOptions options)
        => run = Task.Run(() => RunAsync(frames, id, options));

    private async Task RunAsync(ICameraFrameSource frames, Guid id, CameraOptions options)
    {
        Process? encoder = null;
        CameraProcessOutput? stdout = null, stderr = null;
        CameraProcessInput? stdin = null;
        Task reading = Task.CompletedTask, errors = Task.CompletedTask;
        var pending = new ConcurrentQueue<(DateTimeOffset EnqueuedAt, uint Timestamp)>();
        string? lastFrame = null;
        uint? previousTimestamp = null;
        try
        {
            encoder = Process.Start(CreateEncoderStartInfo(options))
                ?? throw new IOException("Camera video encoder unavailable.");
            stdin = new CameraProcessInput(encoder.StandardInput.BaseStream, stop.Token);
            stdout = new CameraProcessOutput(encoder.StandardOutput.BaseStream, stop.Token);
            stderr = new CameraProcessOutput(encoder.StandardError.BaseStream, stop.Token);
            errors = DrainAsync(stderr.Stream, stop.Token);
            reading = H264AccessUnits.ReadAsync(stdout.Stream, bytes =>
            {
                if (!pending.TryDequeue(out var source))
                    throw new IOException("Camera video encoder lost frame alignment.");
                if (DateTimeOffset.UtcNow - source.EnqueuedAt > MaximumEncoderAge)
                    throw new IOException("Camera video encoder backlog expired.");
                var duration = previousTimestamp.HasValue ? unchecked(source.Timestamp - previousTimestamp.Value) : 3600u;
                previousTimestamp = source.Timestamp;
                // SendCapturedFrame uses this exact timestamp on every RTP packet.
                // No FPS conversion or timestamp invented from encode completion time.
                Frame?.Invoke(bytes, H264Packetiser.ParseNals(bytes).Any(n => (n.NAL[0] & 31) == 5),
                    Math.Clamp(duration, 750u, 180000u), source.Timestamp);
            }, stop.Token);

            while (!stop.IsCancellationRequested)
            {
                if (reading.IsFaulted) await reading;
                if (reading.IsCompleted || encoder.HasExited)
                    throw new IOException("Camera video encoder ended.");
                if (pending.TryPeek(out var oldest) && DateTimeOffset.UtcNow - oldest.EnqueuedAt > MaximumEncoderAge)
                    throw new IOException("Camera video encoder backlog expired.");
                // Decoder output can arrive in a burst. Bound in-flight images
                // and sample the latest JPEG again after the encoder catches up.
                if (pending.Count >= MaximumPendingFrames)
                {
                    await Task.Delay(10, stop.Token);
                    continue;
                }
                var frame = frames.Capture(id);
                if (frame == null || frame.FrameId == lastFrame || frame.RtpTimestamp == null
                    || DateTimeOffset.UtcNow - frame.CapturedAt > MaximumFrameAge)
                {
                    await Task.Delay(10, stop.Token);
                    continue;
                }
                // Do not drop encoded P-frames: restart a failed source at a new
                // keyframe instead. Before encoding, Capture naturally skips old JPEGs.
                lastFrame = frame.FrameId;
                pending.Enqueue((DateTimeOffset.UtcNow, frame.RtpTimestamp.Value));
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                timeout.CancelAfter(WriteTimeout);
                await stdin.WriteAsync(frame.Jpeg, timeout.Token);
            }
        }
        catch (Exception exception)
        {
            // Only our own fixed reason strings are exposed for diagnostics.
            FailureReason = exception is IOException && exception.Message.StartsWith("Camera video ", StringComparison.Ordinal)
                ? exception.Message : exception.GetType().Name;
        }
        finally
        {
            stop.Cancel();
            if (encoder != null)
            {
                try { if (!encoder.HasExited) encoder.Kill(true); } catch (InvalidOperationException) { }
                try
                {
                    await encoder.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3));
                    await Task.WhenAll(reading, errors).WaitAsync(TimeSpan.FromSeconds(2));
                }
                catch (Exception) { }
                if (stdout != null) await stdout.DisposeAsync();
                if (stderr != null) await stderr.DisposeAsync();
                if (stdin != null) await stdin.DisposeAsync();
                encoder.Dispose();
            }
        }
    }

    private static ProcessStartInfo CreateEncoderStartInfo(CameraOptions options)
    {
        var start = new ProcessStartInfo(options.FfmpegPath) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in new[] { "-hide_banner", "-loglevel", "error", "-nostdin", "-protocol_whitelist", "pipe",
            "-analyzeduration", "1", "-probesize", "32", "-fpsprobesize", "0", "-threads", "1", "-filter_threads", "1",
            // image2pipe reads 4 KiB packets, which can buffer many tiny JPEGs.
            // Keep AVIO buffering: direct reads can discard a JPEG during probing
            // on FFmpeg 5.x, shifting every later image away from its queued RTP.
            // Small raw packets still bound how much input a read waits for.
            "-blocksize", "256",
            "-f", "mjpeg", "-raw_packet_size", "256", "-framerate", "25", "-i", "pipe:0", "-an",
            "-vf", "scale=w='min(1280,iw)':h='min(720,ih)':force_original_aspect_ratio=decrease:force_divisible_by=2",
            "-fps_mode", "passthrough", "-c:v", "libx264", "-preset", "ultrafast", "-tune", "zerolatency",
            "-profile:v", "baseline", "-pix_fmt", "yuv420p", "-threads", "1", "-bf", "0", "-crf", "18",
            "-maxrate", "4000k", "-bufsize", "1000k", "-x264-params", "aud=1:repeat-headers=1:keyint=12:min-keyint=1:scenecut=0",
            "-flush_packets", "1", "-f", "h264", "pipe:1" }) start.ArgumentList.Add(arg);
        return start;
    }

    private static async Task DrainAsync(Stream stream, CancellationToken ct)
    {
        var buffer = new byte[4096];
        while (await stream.ReadAsync(buffer, ct) > 0) { }
    }

    public async ValueTask DisposeAsync()
    {
        stop.Cancel();
        try { await run.WaitAsync(TimeSpan.FromSeconds(5)); } catch (Exception) { }
    }
}
