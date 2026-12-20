using System.Diagnostics;
using System.Threading.Channels;
using SIPSorcery.Net;

namespace SmartPool.Infrastructure.Cameras;

// One source per camera. Browser peers share this source and the existing RTSP worker.
internal sealed class CameraWebRtcSource : IWebRtcVideoSource
{
    private readonly Channel<CameraEncodedFrame> input = Channel.CreateBounded<CameraEncodedFrame>(32);
    private readonly CancellationTokenSource stop = new();
    private readonly IDisposable subscription;
    private readonly Task run;
    private long queuedBytes;
    private bool? passthrough;
    private readonly bool allowPassthrough;
    private readonly byte maximumLevel;
    public bool Failed => run.IsCompleted;
    public bool Transcoding => passthrough != true;
    public event Action<byte[], bool, uint, uint?>? Frame;

    public CameraWebRtcSource(CameraService cameras, Guid id, CameraOptions options, bool allowPassthrough = true, string profile = "42e01f")
    {
        this.allowPassthrough = allowPassthrough;
        maximumLevel = CameraH264Profile.TryGetLevel(profile, out var level) ? level : (byte)31;
        subscription = cameras.Subscribe(id, Offer);
        run = Task.Run(() => RunAsync(options));
    }

    private void Offer(CameraEncodedFrame frame)
    {
        if (stop.IsCancellationRequested) return;
        if (Interlocked.Add(ref queuedBytes, frame.Data.Length) > 4 * 1024 * 1024 || !input.Writer.TryWrite(frame))
        {
            Interlocked.Add(ref queuedBytes, -frame.Data.Length);
            stop.Cancel(); // Resync with a fresh session instead of building a latency queue.
        }
    }

    private async Task RunAsync(CameraOptions options)
    {
        Process? encoder = null;
        CameraProcessOutput? stdout = null, stderr = null;
        CameraProcessInput? stdin = null;
        Task output = Task.CompletedTask, errors = Task.CompletedTask;
        uint? previousTimestamp = null;
        var previousArrival = DateTimeOffset.UtcNow;
        try
        {
            await foreach (var frame in input.Reader.ReadAllAsync(stop.Token))
            {
                Interlocked.Add(ref queuedBytes, -frame.Data.Length);
                if (passthrough == null)
                {
                    if (!frame.IsKeyFrame) continue;
                    passthrough = allowPassthrough && frame.Format == "h264" && CameraH264Profile.CanPassthrough(frame.Data);
                    if (!passthrough.Value)
                    {
                        var start = new ProcessStartInfo(options.FfmpegPath)
                        {
                            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
                            RedirectStandardOutput = true, RedirectStandardError = true
                        };
                        foreach (var arg in new[] {
                            "-hide_banner", "-loglevel", "error", "-nostdin", "-protocol_whitelist", "pipe",
                            "-use_wallclock_as_timestamps", "1", "-analyzeduration", "1", "-probesize", "32768", "-fpsprobesize", "0",
                            "-threads", "1", "-filter_threads", "1", "-flags", "low_delay",
                            "-f", frame.Format, "-i", "pipe:0", "-an", "-vf", "scale=w='min(1280,iw)':h=-2,fps=15",
                            "-c:v", "libx264", "-preset", "ultrafast", "-tune", "zerolatency", "-profile:v", "baseline", "-level:v", "3.1",
                            "-pix_fmt", "yuv420p", "-threads", "2", "-bf", "0", "-b:v", "1500k", "-maxrate", "2000k", "-bufsize", "1000k",
                            "-x264-params", "aud=1:repeat-headers=1:keyint=15:min-keyint=15:scenecut=0",
                            "-flush_packets", "1", "-f", "h264", "pipe:1"
                        }) start.ArgumentList.Add(arg);
                        encoder = Process.Start(start) ?? throw new IOException("Video encoder unavailable.");
                        stdin = new CameraProcessInput(encoder.StandardInput.BaseStream, stop.Token);
                        stdout = new CameraProcessOutput(encoder.StandardOutput.BaseStream, stop.Token);
                        stderr = new CameraProcessOutput(encoder.StandardError.BaseStream, stop.Token);
                        output = H264AccessUnits.ReadAsync(stdout.Stream,
                            bytes => Frame?.Invoke(bytes, H264Packetiser.ParseNals(bytes).Any(n => (n.NAL[0] & 31) == 5), 6000, null), stop.Token);
                        errors = DrainAsync(stderr.Stream, stop.Token);
                    }
                }
                if (passthrough == true)
                {
                    if (frame.IsKeyFrame && (!CameraH264Profile.TryGetLevel(CameraH264Profile.GetProfileLevelId(frame.Data), out var level) || level > maximumLevel))
                        throw new IOException("Camera profile changed; renegotiation required.");
                    var duration = previousTimestamp.HasValue ? unchecked(frame.RtpTimestamp - previousTimestamp.Value) : 3600u;
                    var arrival = DateTimeOffset.UtcNow;
                    // Publisher replay bắt đầu RTP timestamp mới; không biến seam ngắn thành
                    // bước nhảy nhân tạo 2 giây trong timeline của trình duyệt.
                    if (duration > 180000) duration = (uint)Math.Clamp((arrival - previousArrival).TotalSeconds * 90000, 750, 180000);
                    previousArrival = arrival;
                    previousTimestamp = frame.RtpTimestamp;
                    Frame?.Invoke(frame.Data, frame.IsKeyFrame, Math.Clamp(duration, 750u, 180000u), frame.RtpTimestamp);
                }
                else
                {
                    if (output.IsCompleted || encoder!.HasExited) throw new IOException("Video encoder ended.");
                    await stdin!.WriteAsync(frame.Data, stop.Token);
                }
            }
        }
        catch (Exception) { /* Encoded data and FFmpeg diagnostics never enter logs. */ }
        finally
        {
            subscription.Dispose();
            stop.Cancel();
            if (encoder != null)
            {
                try { if (!encoder.HasExited) encoder.Kill(true); } catch (InvalidOperationException) { }
                try { await encoder.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3)); await Task.WhenAll(output, errors).WaitAsync(TimeSpan.FromSeconds(2)); } catch (Exception) { }
                if (stdout != null) await stdout.DisposeAsync();
                if (stderr != null) await stderr.DisposeAsync();
                if (stdin != null) await stdin.DisposeAsync();
                encoder.Dispose();
            }
        }
    }

    private static async Task DrainAsync(Stream stream, CancellationToken token)
    {
        var buffer = new byte[4096];
        while (await stream.ReadAsync(buffer, token) > 0) { }
    }

    public async ValueTask DisposeAsync()
    {
        subscription.Dispose();
        stop.Cancel();
        input.Writer.TryComplete();
        try { await run.WaitAsync(TimeSpan.FromSeconds(5)); } catch (Exception) { }
    }
}
