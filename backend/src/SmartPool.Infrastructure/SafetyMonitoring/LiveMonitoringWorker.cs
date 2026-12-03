using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SmartPool.Application.Features.SafetyMonitoring;
using SmartPool.Application.Interfaces.Services;
using SmartPool.Infrastructure.Persistence.DbContext;

namespace SmartPool.Infrastructure.SafetyMonitoring;

public sealed class LiveMonitoringWorker(IServiceScopeFactory scopes, ICameraService cameras, ICameraFrameSource frames, CameraAnalysisState state,
    IOptions<MonitoringOptions> options, IOptions<RiskOptions> risk, AlertSnapshotQueue snapshots, ILogger<LiveMonitoringWorker> logger,
    CameraDiagnostics? diagnostics = null) : BackgroundService
{
    private static readonly TimeSpan MaxInferenceAge = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan FramePollInterval = TimeSpan.FromMilliseconds(10);
    private static readonly TimeSpan OfflinePollInterval = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan CameraRefreshInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan StartupRetryInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan WorkerRetryInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan SnapshotWarningInterval = TimeSpan.FromSeconds(15);
    private const int DiagnosticItemLimit = 64;
    private const int MinimumLiveCameraCount = 1;
    private const int MaximumLiveCameraCount = 8;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)//quản lý các camera đang hoạt động, khởi tạo worker cho từng camera
    {
        var workers = new Dictionary<Guid, (CancellationTokenSource Stop, Task Run)>();
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    var ids = await SelectCamerasAsync(workers.Keys.ToHashSet(), stoppingToken);
                    foreach (var id in workers.Keys.Except(ids).ToArray())
                    {
                        await StopCameraAsync(id, workers);
                    }
                    foreach (var id in ids.Except(workers.Keys))
                    {
                        var stop = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                        workers.Add(id, (stop, RunCameraAsync(id, stop.Token)));
                    }
                }
                catch (Exception) when (!stoppingToken.IsCancellationRequested)
                { logger.LogWarning("Cannot refresh live camera workers; retrying discovery."); }
                await Task.Delay(CameraRefreshInterval, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally
        {
            foreach (var worker in workers.Values) worker.Stop.Cancel();
            try { await Task.WhenAll(workers.Values.Select(x => x.Run)); }
            finally { foreach (var worker in workers.Values) worker.Stop.Dispose(); }
        }
    }

    // Mỗi camera có worker/tracker riêng: inference và IO của camera chậm không chặn camera khác.
    // MaxLiveCameras giới hạn số model resident; không tạo thêm kết nối RTSP.
    private async Task RunCameraAsync(Guid cameraId, CancellationToken stoppingToken)//khởi tạo ai worker cho từng camera, chạy vòng lặp phân tích video
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (!options.Value.Configured) { await Task.Delay(StartupRetryInterval, stoppingToken); continue; }
                if (cameras.GetStatus(cameraId).State != "Connected" || frames.Capture(cameraId) == null)
                { state.Remove(cameraId); await Task.Delay(OfflinePollInterval, stoppingToken); continue; }
                var threads = Math.Max(1, options.Value.LiveInferenceThreads / Math.Clamp(options.Value.MaxLiveCameras, MinimumLiveCameraCount, MaximumLiveCameraCount));//chia sẻ số luồng inference cho các camera đang hoạt động, tránh quá tải GPU
                await using var ai = new AiWorkerClient(options.Value, inferenceThreads: threads);
                using (var startup = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken))
                { startup.CancelAfter(TimeSpan.FromSeconds(options.Value.WorkerTimeoutSeconds)); await ai.ReadyAsync(startup.Token); }//chờ worker sẵn sàng, nếu quá timeout thì restart worker
                await RunAnalysisSessionAsync(cameraId, ai, stoppingToken);//bắt đầu vòng lặp phân tích video, inference, tracking, risk decision, snapshot staging
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception exception)
            {
                state.Remove(cameraId);
                logger.LogWarning("Live AI monitoring unavailable ({FailureType}). Restarting worker and tracking sessions; no risk is classified as safe.", exception.GetType().Name);
                try { await Task.Delay(WorkerRetryInterval, stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            }
        }
    }

    private async Task<IReadOnlyCollection<Guid>> SelectCamerasAsync(HashSet<Guid> running, CancellationToken ct)//lấy danh sách camera đang hoạt động, chọn camera nào cần khởi tạo worker
    {
        using var scope = scopes.CreateScope();// Không giữ DbContext trong suốt vòng đời worker; tránh memory leak.
        var db = scope.ServiceProvider.GetRequiredService<SmartPoolDbContext>();
        var available = options.Value.Configured
            ? await db.Equipments.AsNoTracking().Where(x => x.IsDeleted != true && x.Status == "Active" && x.Category.Trim().ToLower() == "camera")
                .OrderBy(x => x.Id).Select(x => x.Id).ToListAsync(ct)
            : [];
        return LiveCameraSelection.Select(available.Select(id => (id, cameras.GetStatus(id))),
            running, options.Value.MaxLiveCameras, DateTimeOffset.UtcNow,
            TimeSpan.FromSeconds(Math.Clamp(options.Value.LiveReconnectGraceSeconds, 1, 60)));
    }

    private async Task StopCameraAsync(Guid id, Dictionary<Guid, (CancellationTokenSource Stop, Task Run)> workers)
    {
        var worker = workers[id];
        worker.Stop.Cancel();
        state.Remove(id); // Không giữ metadata cũ trong lúc Windows đóng process GPU.
        await worker.Run;
        worker.Stop.Dispose();
        workers.Remove(id);
        state.Remove(id);
    }

    private async Task RunAnalysisSessionAsync(Guid cameraId, AiWorkerClient ai, CancellationToken stoppingToken)
    {
        // Fresh trackers after process restart, and therefore fresh engine episodes.
        var engine = new RiskDecisionEngine(risk.Value);
        var overlay = new LiveRiskOverlay();
        DateTimeOffset? lastObserved = null;
        string? sourceSession = null, oldTracks = null, oldRisks = null;
        var nextQueueWarning = DateTimeOffset.MinValue;
        var workerSession = Guid.NewGuid().ToString("N");
        logger.LogInformation("Live AI worker ready: {WorkerSession}. Tracking and risk episodes start a new session.", workerSession);
        while (!stoppingToken.IsCancellationRequested)
        {
            var analysisStart = Stopwatch.GetTimestamp();
            var status = cameras.GetStatus(cameraId);
            var captured = frames.Capture(cameraId);// lấy frame mới nhất từ camera, nếu camera offline thì captured = null 
            if (status.State != "Connected" || captured == null)
            { state.Remove(cameraId); await Task.Delay(OfflinePollInterval, stoppingToken); continue; }
            var timestamp = captured.CapturedAt;
            if (lastObserved >= timestamp) { await Task.Delay(FramePollInterval, stoppingToken); continue; }
            var resetTracker = status.AnalysisSession != null && sourceSession != status.AnalysisSession;
            if (resetTracker)
            {
                // Một lượt video simulator = một RTSP session; không mang track/window qua lượt mới.
                sourceSession = status.AnalysisSession;
                logger.LogInformation("Camera {CameraId} simulator session changed to {CameraSession}; resetting its tracking and risk window.", cameraId, status.AnalysisSession);
                engine = new RiskDecisionEngine(risk.Value);
                overlay.Clear();
                state.Remove(cameraId);
            }
            lastObserved = timestamp;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(options.Value.WorkerTimeoutSeconds));
            var inferenceStart = Stopwatch.GetTimestamp();
            using var result = await ai.InferAsync(cameraId, captured.Jpeg, resetTracker, timeout.Token, timestamp);// inference frame mới nhất, nếu inference quá chậm thì timeout và restart worker
            var inferenceMs = Stopwatch.GetElapsedTime(inferenceStart).TotalMilliseconds;
            var detections = AiWorkerClient.Detections(result);// inference mới nhất được dùng để update tracker và risk decision, nếu inference quá chậm thì bỏ qua frame cũ
            // Ignore stale inference rather than painting old boxes or claiming current safety.
            var currentStatus = cameras.GetStatus(cameraId);
            if (currentStatus.State != "Connected" || currentStatus.AnalysisSession != status.AnalysisSession ||
                DateTimeOffset.UtcNow - timestamp > MaxInferenceAge)
            { state.Remove(cameraId); await Task.Delay(FramePollInterval, stoppingToken); continue; }
            var observedSeconds = timestamp.ToUnixTimeMilliseconds() / 1000.0;
            var decisions = engine.Observe(observedSeconds, detections);// inference mới nhất được dùng để update tracker và risk decision, nếu inference quá chậm thì bỏ qua frame cũ
            var activeTrackIds = engine.ActiveTrackIds();
            var display = overlay.Update(observedSeconds, detections, decisions, activeTrackIds);
            RecordFrameDiagnostics(cameraId, captured, inferenceMs, detections, activeTrackIds,
                display, decisions.Count, status.AnalysisSession, workerSession);
            (oldTracks, oldRisks) = LogRiskChanges(cameraId, detections, decisions, timestamp, oldTracks, oldRisks);
            // Paired viewers need the same latched geometry as the canvas
            // viewers, even when confidence is below the evidence threshold.
            var renderStart = Stopwatch.GetTimestamp();
            var annotated = display.Rendered.Count == 0 ? captured.Jpeg : await ai.RenderAsync(display.Rendered, timeout.Token);
            var renderMs = display.Rendered.Count == 0 ? 0 : Stopwatch.GetElapsedTime(renderStart).TotalMilliseconds;
            stoppingToken.ThrowIfCancellationRequested();
            state.Set(cameraId, captured.FrameId, timestamp, decisions, annotated, detections, inferenceMs, captured.RtpTimestamp,
                workerSession + ":" + (status.AnalysisSession ?? "camera"), activeTrackIds, renderMs,
                Stopwatch.GetElapsedTime(analysisStart).TotalMilliseconds, display.Current);
            // Video được phát ngay; broadcaster riêng gửi metadata mới nhất.
            // Client chậm/SignalR không được giữ vòng inference.
            nextQueueWarning = StageSnapshots(cameraId, captured, annotated, detections, decisions,
                nextQueueWarning, stoppingToken);
            // Inference reads the newest decoded frame; do not add a quarter-second pause per cycle.
            await Task.Delay(FramePollInterval, stoppingToken);
        }
    }

    private void RecordFrameDiagnostics(Guid cameraId, CameraCapturedFrame captured, double inferenceMs,
        TrackedDetection[] detections, IReadOnlyList<string> activeTrackIds,
        (IReadOnlyList<RiskDecision> Rendered, IReadOnlyList<RiskDecision> Current) display,
        int decisionCount, string? cameraSession, string workerSession)
    {
        if (diagnostics?.ShouldSampleFrame(cameraId, DateTimeOffset.UtcNow) == true)
        {
            diagnostics.Record(new CameraDiagnosticEvent(DateTimeOffset.UtcNow, "camera_analysis_frame", cameraId,
                captured.FrameId, captured.RtpTimestamp, captured.CapturedAt, inferenceMs, detections.Length,
                detections.Select(d => new DiagnosticDetection(d.TrackId, d.Class, d.Confidence, d.Box)).Take(DiagnosticItemLimit).ToArray(),
                activeTrackIds.Take(DiagnosticItemLimit).ToArray(),
                display.Rendered.Select(d => new DiagnosticBox(d.TrackId, d.Episode, d.Severity, d.Box)).Take(DiagnosticItemLimit).ToArray(),
                display.Current.Select(d => new DiagnosticBox(d.TrackId, d.Episode, d.Severity, d.Box)).Take(DiagnosticItemLimit).ToArray(),
                decisionCount, display.Rendered.Count, cameraSession, workerSession,
                RenderMilliseconds: null, AnalysisMilliseconds: null));
        }
    }

    private (string Tracks, string Risks) LogRiskChanges(Guid cameraId, TrackedDetection[] detections,
        IReadOnlyList<RiskDecision> decisions, DateTimeOffset timestamp, string? oldTracks, string? oldRisks)
    {
        var tracks = string.Join(",", detections.Select(d => d.TrackId).Distinct().OrderBy(value => value, StringComparer.Ordinal));
        if (oldTracks != tracks)
        {
            logger.LogInformation("Camera {CameraId} tracks changed: [{PreviousTracks}] -> [{Tracks}] at {ObservedAt}.", cameraId, oldTracks, tracks, timestamp);
        }
        var risks = string.Join(",", decisions.OrderBy(d => d.TrackId, StringComparer.Ordinal).Select(d => $"{d.TrackId}:{d.Severity}:{d.Episode}"));
        if (oldRisks != risks)
        {
            logger.LogInformation("Camera {CameraId} active risk boxes changed: [{PreviousRisks}] -> [{Risks}] at {ObservedAt}. Empty means no current risk box, not confirmed recovery.", cameraId, oldRisks, risks, timestamp);
        }
        return (tracks, risks);
    }

    private DateTimeOffset StageSnapshots(Guid cameraId, CameraCapturedFrame captured, byte[] annotated,
        TrackedDetection[] detections, IReadOnlyList<RiskDecision> decisions,
        DateTimeOffset nextQueueWarning, CancellationToken stoppingToken)
    {
        foreach (var decision in decisions)
        {
            try
            {
                var accepted = snapshots.TryStage(new RecordRiskCommand(cameraId, decision,
                    detections.First(x => x.TrackId == decision.TrackId).Confidence, captured.CapturedAt.UtcDateTime), captured.Jpeg, annotated);
                if (!accepted && DateTimeOffset.UtcNow >= nextQueueWarning)
                {
                    logger.LogWarning("Camera {CameraId} snapshot refused by bounded queue ({RejectedSnapshots} total); later observations will retry.", cameraId, snapshots.RejectedSnapshots);
                    nextQueueWarning = DateTimeOffset.UtcNow.Add(SnapshotWarningInterval);
                }
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            { logger.LogWarning("Cannot stage snapshot for camera {CameraId} ({FailureType}); no imageless alert was saved.", cameraId, exception.GetType().Name); }
        }
        return nextQueueWarning;
    }
}
