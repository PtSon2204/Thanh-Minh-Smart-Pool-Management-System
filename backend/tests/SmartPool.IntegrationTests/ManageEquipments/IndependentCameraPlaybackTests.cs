using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;
using SmartPool.Application.Interfaces.Services;
using SmartPool.Infrastructure.Cameras;
using SmartPool.Infrastructure.SafetyMonitoring;

namespace SmartPool.IntegrationTests.ManageEquipments;

public sealed partial class CameraStreamEquipmentTests
{
    [CameraFact]
    [Trait("SafetyScope", "true")]
    public async Task DecodedPlaybackEncoder_PreservesEveryNumberedJpeg_IncludingProbeFrames()
    {
        var ffmpeg = CameraTestEnvironment.GetRequiredFfmpeg();
        var generate = new ProcessStartInfo(ffmpeg);
        foreach (var argument in new[] { "-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", "color=black:s=64x64:r=25",
            "-vf", "geq=lum='16+12*mod(N,16)':cb=128:cr=128", "-frames:v", "16", "-c:v", "mjpeg", "-q:v", "2",
            "-threads", "1", "-f", "image2pipe", "pipe:1" }) generate.ArgumentList.Add(argument);
        var jpegs = await CaptureProcessAsync(generate, []);
        // Exercise the production arguments, not a separate copy that can drift.
        var encoderType = typeof(CameraStreamService).Assembly.GetType("SmartPool.Infrastructure.Cameras.CameraDecodedVideoSource")!;
        var encode = (ProcessStartInfo)encoderType.GetMethod("CreateEncoderStartInfo",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(null, [new CameraOptions { FfmpegPath = ffmpeg }])!;
        var h264 = await CaptureProcessAsync(encode, jpegs);
        var decode = new ProcessStartInfo(ffmpeg);
        foreach (var argument in new[] { "-hide_banner", "-loglevel", "error", "-f", "h264", "-i", "pipe:0",
            "-vf", "scale=1:1", "-threads", "1", "-f", "rawvideo", "-pix_fmt", "rgb24", "pipe:1" }) decode.ArgumentList.Add(argument);
        var pixels = await CaptureProcessAsync(decode, h264);
        Assert.Equal(16 * 3, pixels.Length);
        for (var frame = 0; frame < 16; frame++)
            Assert.Equal(frame, (int)Math.Round(pixels[frame * 3] * 219 / 255.0 / 12));
    }

    private static async Task<byte[]> CaptureProcessAsync(ProcessStartInfo start, byte[] input)
    {
        start.UseShellExecute = false; start.CreateNoWindow = true;
        start.RedirectStandardInput = start.RedirectStandardOutput = start.RedirectStandardError = true;
        using var process = Process.Start(start)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var cancel = timeout.Token.Register(() => { try { process.Kill(true); } catch (InvalidOperationException) { } });
        var error = process.StandardError.ReadToEndAsync();
        using var output = new MemoryStream();
        var reading = process.StandardOutput.BaseStream.CopyToAsync(output, timeout.Token);
        await process.StandardInput.BaseStream.WriteAsync(input, timeout.Token);
        process.StandardInput.Close();
        await process.WaitForExitAsync(timeout.Token); await reading;
        Assert.True(process.ExitCode == 0, await error);
        return output.ToArray();
    }

    [CameraTheory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("SafetyScope", "true")]
    public async Task SmoothPlayback_WithoutAiUpdates_ContinuesVideoWithSourceRtpAndSharedConnection(bool hevc)
    {
        var ffmpeg = CameraTestEnvironment.GetRequiredFfmpeg();
        await using var rtsp = await LocalRtspCamera.StartNumberedAsync(ffmpeg, hevc);
        var options = Options.Create(new CameraOptions { FfmpegPath = ffmpeg,
            AllowedEndpoints = [new() { Host = "127.0.0.1", Port = rtsp.Port }] });
        await using var cameras = new CameraService(new CameraAddressPolicy(options), new CameraFrameDecoder(options),
            new EphemeralDataProtectionProvider(), options, TimeProvider.System, NullLogger<CameraService>.Instance);
        var id = Guid.NewGuid();
        await using (var registration = await cameras.PrepareAsync(new() { StreamUrl = rtsp.Url }, default))
        {
            registration.Publish(id);
            registration.Confirm();
        }
        await using var decoded = new CameraFrameSource(cameras, options);
        var clock = new RecordingCameraFrames(decoded);
        // Only the configured gate is needed. No model process is started and
        // no analysis.Set event is published throughout this transport test.
        var monitoring = Options.Create(new MonitoringOptions { Enabled = true,
            PythonPath = ffmpeg, WorkerPath = ffmpeg, ModelPath = ffmpeg });
        var analysis = new CameraAnalysisState(cameras, monitoring);
        CameraTestEnvironment.ConfigureWebRtcPorts(options.Value);
        using var streams = new CameraStreamService(cameras, options, analysis, clock);
        await streams.StartAsync(default);
        using var peer = new RTCPeerConnection(new RTCConfiguration { X_ICEIncludeAllInterfaceAddresses = true, X_GatherTimeoutMs = 10000 });
        peer.addTrack(new MediaStreamTrack(new VideoFormat(VideoCodecsEnum.H264, 96, 90000,
            "packetization-mode=1;profile-level-id=42e01f;level-asymmetry-allowed=1"), MediaStreamStatusEnum.RecvOnly));
        var received = new ConcurrentDictionary<uint, byte[]>();
        peer.OnVideoFrameReceived += (_, timestamp, bytes, _) => received.TryAdd(timestamp, bytes);
        var offer = peer.createOffer(new RTCOfferOptions { X_WaitForIceGatheringToComplete = true });
        await peer.setLocalDescription(offer);
        var view = await streams.OpenAsync(id, "independent-video", new("offer", offer.sdp, true, true), default);
        var sourceMap = (System.Collections.IDictionary)typeof(CameraStreamService)
            .GetField("sources", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(streams)!;
        var diagnosticSource = sourceMap.Values.Cast<object>().Single();
        try
        {
            Assert.Equal(SetDescriptionResultEnum.OK, peer.setRemoteDescription(new RTCSessionDescriptionInit
                { type = RTCSdpType.answer, sdp = view.Sdp }));
            var deadline = DateTimeOffset.UtcNow.AddSeconds(20);
            while (received.Count < 12 && DateTimeOffset.UtcNow < deadline)
            {
                clock.Capture(id);
                await Task.Delay(10);
            }
            var reasons = diagnosticSource.GetType().GetProperty("FailureReason")?.GetValue(diagnosticSource) ?? "no source failure";
            Assert.True(received.Count >= 12, $"Only {received.Count} video frames arrived without AI updates (HEVC={hevc}); decoded timestamps={clock.Seen.Count}; {reasons}.");
            var before = received.Count;
            // Explicitly clear analysis as during an AI restart; video must continue.
            analysis.Remove(id);
            deadline = DateTimeOffset.UtcNow.AddSeconds(4);
            while (received.Count < before + 8 && DateTimeOffset.UtcNow < deadline)
            {
                clock.Capture(id);
                await Task.Delay(10);
            }
            Assert.True(received.Count >= before + 8, "AI silence must not freeze the video source.");
            Assert.Equal(1, rtsp.AcceptedConnections);
            var status = await streams.GetStatusAsync(id, view.ViewId, "independent-video", default);
            Assert.Equal("Connected", status.State);
            if (hevc) Assert.True(status.Transcoding);
            var matches = received.Where(entry => clock.Seen.ContainsKey(entry.Key)
                && H264Packetiser.ParseNals(entry.Value).Any(n => (n.NAL[0] & 31) == 5)).Take(2).ToArray();
            Assert.NotEmpty(matches);
            foreach (var sample in matches)
            {
                // Source pixels encode a frame number. Validate the output's
                // actual pixels against its RTP, not merely monotonic timestamps.
                var pixel = await PixelAsync(ffmpeg, sample.Value);
                var pixelId = (int)Math.Round(pixel[0] * 219 / 255.0 / 12);
                var rtpId = (int)(sample.Key / 9000 % 16);
                Assert.Equal(rtpId, pixelId);
            }
        }
        finally
        {
            await streams.CloseAsync(id, view.ViewId, "independent-video");
            await streams.StopAsync(default);
        }
    }

    private sealed class RecordingCameraFrames(ICameraFrameSource inner) : ICameraFrameSource
    {
        public ConcurrentDictionary<uint, bool> Seen { get; } = new();
        public CameraCapturedFrame? Capture(Guid id)
        {
            var frame = inner.Capture(id);
            if (frame?.RtpTimestamp is uint timestamp) Seen.TryAdd(timestamp, true);
            return frame;
        }
    }
}
