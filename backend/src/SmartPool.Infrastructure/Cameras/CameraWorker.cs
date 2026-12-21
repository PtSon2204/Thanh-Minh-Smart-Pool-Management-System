using SmartPool.Application.Features.ManageEquipments.Cameras;
using SmartPool.Application.Features.ManageEquipments;
using System.Net;
using System.Threading.Channels;
using SharpRTSPClient;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SmartPool.Application.Interfaces.Services;

namespace SmartPool.Infrastructure.Cameras;

internal sealed class CameraWorker : IAsyncDisposable
{
    private const int DecoderQueueCapacity = 1;
    private const int DecoderHealthPollMilliseconds = 250;
    private const int ProcessCleanupTimeoutSeconds = 3;
    private const int DisposeTimeoutSeconds = 5;
    private const int MinimumConnectionTimeoutSeconds = 2;
    private const int MaximumConnectionTimeoutSeconds = 60;
    private const int MinimumFrameStaleSeconds = 3;
    private const int MaximumFrameStaleSeconds = 60;
    private const int PreviewIntervalSeconds = 2;

    private readonly object gate = new();
    private readonly CancellationTokenSource stop = new();
    private readonly Task work;
    private RTSPClient? currentClient;
    private string state = "Connecting";
    private string? analysisSession;
    private readonly bool simulator;
    private DateTimeOffset? lastFrameAt;
    private byte[]? jpeg;
    private readonly TimeProvider timeProvider;
    private readonly CameraOptions options;
    private event Action<CameraEncodedFrame>? liveFrames;
    private int continuousDecoders;
    private bool smoothPlayback;
    private string? h264ProfileLevelId;

    internal IDisposable Subscribe(Action<CameraEncodedFrame> receive, bool continuousDecoder = false)
    {
        if (continuousDecoder) Interlocked.Increment(ref continuousDecoders);//tăng biến nguyên tử
        liveFrames += receive;//đăng ký một phương thức nhận các khung hình được mã hóa từ camera
        return new Subscription(() =>
        {
            liveFrames -= receive;//hủy đăng ký phương thức nhận
            if (continuousDecoder) Interlocked.Decrement(ref continuousDecoders);
        });
    }
    public Guid? EquipmentId { get; set; }
    public bool Registered { get; set; }
    public TaskCompletionSource<CameraConnectionException?> FirstFrame { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public CameraWorker(CameraConnectionConfiguration configuration, CameraTarget target, ICameraFrameDecoder decoder,
        CameraOptions options, TimeProvider timeProvider, ILogger logger)
    {
        this.timeProvider = timeProvider;
        this.options = options;
        simulator = target.Simulator;
        work = Task.Run(async () =>
        {
            var clock = new CameraRtpClock();
            while (!stop.IsCancellationRequested)
            {
                clock.NewSource();
                var frames = Channel.CreateBounded<(byte[] Data, string Format)>(new BoundedChannelOptions(DecoderQueueCapacity) { FullMode = BoundedChannelFullMode.DropOldest });
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                Task receiving = Task.CompletedTask;
                Task decoding = Task.CompletedTask;
                // Library logs can contain authorization headers; use only our safe reason codes.
                var client = new RTSPClient(NullLoggerFactory.Instance)
                {
                    AcceptTrack = track => track.Kind == TrackKind.Video && track.AcceptedSoFar == 0
                        && track.Codec.ToUpperInvariant() is "H264" or "H265" or "JPEG"
                };
                currentClient = client;
                var ended = new TaskCompletionSource<StoppedReason>(TaskCreationOptions.RunContinuationsAsynchronously);
                client.Stopped += (_, e) => ended.TrySetResult(e.Reason);
                var assembler = new CameraKeyFrame();
                var accessUnits = new CameraRtpFrameBuffer();
                client.NewTrack += (_, e) => { lock (assembler) assembler.Configure(e.Codec, e.StreamConfigurationData); };
                DateTimeOffset nextDecode = DateTimeOffset.MinValue;
                var receivedAt = timeProvider.GetUtcNow();
                client.ReceivedData += (_, frame) =>
                {
                    lock (assembler)
                    {
                        receivedAt = timeProvider.GetUtcNow();
                        var picture = accessUnits.Push(frame.Data.RtpTimestamp, receivedAt, frame.Data.Data);
                        if (picture == null) return;
                        var listeners = liveFrames;
                        var encoded = assembler.Read(picture.Parts, listeners != null || picture.CapturedAt >= nextDecode, keyFramesOnly: listeners == null);
                        if (encoded == null) return;
                        var timestamp = clock.Observe(picture.Timestamp, picture.CapturedAt);
                        if (encoded.Value.IsKeyFrame)
                            lock (gate)
                            {
                                h264ProfileLevelId = encoded.Value.Format == "h264" ? CameraH264Profile.GetProfileLevelId(encoded.Value.Data) : null;
                                smoothPlayback = encoded.Value.Format == "h264" && CameraH264Profile.CanPassthrough(encoded.Value.Data);
                            }
                        if (encoded.Value.IsKeyFrame && picture.CapturedAt >= nextDecode &&
                            (Volatile.Read(ref continuousDecoders) == 0 || GetStatus().State != "Connected"))
                        {
                            frames.Writer.TryWrite((encoded.Value.Data, encoded.Value.Format));
                            nextDecode = picture.CapturedAt.AddSeconds(PreviewIntervalSeconds);
                        }
                        listeners?.Invoke(new CameraEncodedFrame(encoded.Value.Data, encoded.Value.Format, encoded.Value.IsKeyFrame, timestamp, picture.CapturedAt));
                    }
                };
                try
                {
                    SetState("Connecting");
                    lock (gate) analysisSession = simulator ? Guid.NewGuid().ToString("N") : null;
                    // Connect is synchronous in this library. Bound the caller's wait and
                    // stop again if a cancelled TCP connect completes later.
                    var connecting = Task.Run(() =>
                    {
                        try { client.Connect(target.Uri, RTPTransport.TCP, new NetworkCredential(configuration.Username, configuration.Password)); }
                        catch (Exception) when (attempt.IsCancellationRequested) { }
                        finally { if (attempt.IsCancellationRequested) try { client.Stop(); } catch (Exception) { } }
                    });
                    receiving = connecting;
                    await connecting.WaitAsync(TimeSpan.FromSeconds(Math.Clamp(options.ConnectionTimeoutSeconds, MinimumConnectionTimeoutSeconds, MaximumConnectionTimeoutSeconds)), attempt.Token);
                    receiving = Task.Run(async () =>
                    {
                        while (!ended.Task.IsCompleted)
                        {
                            await Task.Delay(DecoderHealthPollMilliseconds, attempt.Token);
                            if (ended.Task.IsCompleted) break;
                            lock (assembler)
                            {
                                if (client.StreamingFinished() || timeProvider.GetUtcNow() - receivedAt > TimeSpan.FromSeconds(Math.Clamp(options.FrameStaleSeconds, MinimumFrameStaleSeconds, MaximumFrameStaleSeconds)))
                                    throw new IOException("Camera stream ended.");
                            }
                        }
                        if (await ended.Task == StoppedReason.Unauthorized) throw new CameraAuthenticationException();
                        throw new IOException("Camera stream ended.");
                    }, attempt.Token);
                    decoding = Task.Run(async () =>
                    {
                        await foreach (var encoded in frames.Reader.ReadAllAsync(attempt.Token))
                        {
                            var image = await decoder.DecodeAsync(encoded.Data, encoded.Format, attempt.Token);
                            if (image == null) continue;
                            lock (gate) { jpeg = image; lastFrameAt = timeProvider.GetUtcNow(); state = "Connected"; }
                            FirstFrame.TrySetResult(null);
                        }
                    }, attempt.Token);
                    await await Task.WhenAny(receiving, decoding);
                    throw new IOException("Camera stream ended.");
                }
                catch (Exception exception) when (!stop.IsCancellationRequested)
                {
                    var authenticationFailed = exception is CameraAuthenticationException;
                    var code = authenticationFailed ? "AuthenticationFailed" : "StreamUnavailable";
                    SetState(authenticationFailed ? "Error" : "Disconnected");
                    FirstFrame.TrySetResult(new CameraConnectionException(code, authenticationFailed
                        ? "Không thể xác thực với camera. Vui lòng kiểm tra username/password."
                        : "Không thể kết nối đến camera. Vui lòng kiểm tra cấu hình kết nối."));
                    // The library exception may contain a URI or credentials. Log only safe identifiers.
                    logger.LogWarning("Camera {EquipmentId} connection lost: {Reason}", EquipmentId, code);
                }
                catch (Exception) when (stop.IsCancellationRequested) { }
                finally
                {
                    attempt.Cancel();
                    try { client.Dispose(); } catch (Exception) { }
                    currentClient = null;
                    frames.Writer.TryComplete();
                    try { await Task.WhenAll(receiving, decoding).WaitAsync(TimeSpan.FromSeconds(ProcessCleanupTimeoutSeconds)); } catch (Exception) { }
                }
                if (!stop.IsCancellationRequested)
                    try { await Task.Delay(options.GetReconnectDelay(simulator), stop.Token); } catch (OperationCanceledException) { }
            }
        });
    }

    public CameraConnectionStatus GetStatus()
    {
        lock (gate)
        {
            var current = state == "Connected" && (lastFrameAt == null || timeProvider.GetUtcNow() - lastFrameAt > TimeSpan.FromSeconds(Math.Clamp(options.FrameStaleSeconds, MinimumFrameStaleSeconds, MaximumFrameStaleSeconds)))
                ? "Disconnected" : state;
            return new CameraConnectionStatus(current, lastFrameAt) { AnalysisSession = analysisSession, SmoothPlayback = smoothPlayback, H264ProfileLevelId = h264ProfileLevelId };
        }
    }

    public byte[]? GetFrame() { lock (gate) return GetStatus().State == "Connected" ? jpeg : null; }
    internal void UpdateDecodedFrame(byte[] image, DateTimeOffset observed)
    {
        lock (gate)
        {
            // Không để một decoder cũ làm sống lại session đã ngắt hoặc ghi đè frame mới hơn.
            if (state != "Connected" || lastFrameAt >= observed) return;
            jpeg = image; lastFrameAt = observed;
        }
    }
    private void SetState(string value) { lock (gate) { state = value; if (value != "Connected") jpeg = null; } }

    private sealed class CameraAuthenticationException : Exception;
    private sealed class Subscription(Action unsubscribe) : IDisposable
    {
        private Action? release = unsubscribe;
        public void Dispose() => Interlocked.Exchange(ref release, null)?.Invoke();
    }

    public async ValueTask DisposeAsync()
    {
        stop.Cancel();
        try { currentClient?.Dispose(); } catch (Exception) { }
        try { await work.WaitAsync(TimeSpan.FromSeconds(DisposeTimeoutSeconds)); } catch (Exception) { }
        SetState("Disconnected");
    }
}
