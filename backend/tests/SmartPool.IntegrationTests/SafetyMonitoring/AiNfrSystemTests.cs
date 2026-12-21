using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SmartPool.Application.Features.SafetyMonitoring;
using SmartPool.Infrastructure.Cameras;
using SmartPool.Infrastructure.Persistence.DbContext;
using SmartPool.Infrastructure.SafetyMonitoring;

namespace SmartPool.IntegrationTests.SafetyMonitoring;

public sealed partial class SafetyMonitoringTests
{
    // Opt-in measurements. Test bounds are watchdogs, never NFR acceptance targets.
    [AiNfrFact, Trait("SafetyScope", "true"), Trait("TestLevel", "System"), Trait("AiNfr", "true")]
    public async Task AiNfr_ActualLivePipeline_CollectsLoadAndRecoveryEvidence()
    {
        var output = Path.GetFullPath(Environment.GetEnvironmentVariable("SMARTPOOL_AI_NFR_OUTPUT")!);
        var allowed = Path.GetFullPath(Path.Combine(RepositoryRoot(), "outputs")) + Path.DirectorySeparatorChar;
        Assert.StartsWith(allowed, output, StringComparison.OrdinalIgnoreCase);
        Directory.CreateDirectory(output);
        var source = new Uri(Environment.GetEnvironmentVariable("SMARTPOOL_AI_NFR_RTSP_BASE")!);
        Assert.True(source.IsLoopback && source.Scheme == "rtsp" && string.IsNullOrEmpty(source.UserInfo));
        var levels = (Environment.GetEnvironmentVariable("SMARTPOOL_AI_NFR_LOADS") ?? "1,2,4,8").Split(',').Select(int.Parse).ToArray();
        Assert.All(levels, n => Assert.InRange(n, 1, 9));
        var duration = int.Parse(Environment.GetEnvironmentVariable("SMARTPOOL_AI_NFR_SECONDS") ?? "15");
        Assert.InRange(duration, 5, 86400);
        using var longTelemetry = duration > 600 ? new StreamWriter(Path.Combine(output, "endurance-frame-samples.jsonl"), append: false) { AutoFlush = true } : null;
        var longTelemetryGate = new object();
        var sampledSecond = new ConcurrentDictionary<Guid, long>();
        var observations = new ConcurrentQueue<object>();
        var recoveries = new List<object>();
        var loadResults = new List<object>();
        var checks = new List<object>();
        var rateChanges = new List<object>();
        var phaseFailures = new List<object>();
        var completedFrames = new ConcurrentDictionary<Guid, long>();
        var monitor = Stopwatch.StartNew();
        var origin = DateTimeOffset.UtcNow;
        await using var remote = UploadEndpoint(context => { context.Response.StatusCode = 503; return Task.CompletedTask; });
        await remote.StartAsync();
        try
        {
            foreach (var count in levels)
            {
                await File.WriteAllTextAsync(Path.Combine(output, "simulator-request.json"), JsonSerializer.Serialize(new { count }));
                await EventuallyAsync(async () => { var p = Path.Combine(output, "simulator-ready.json"); if (!File.Exists(p)) return false; try { using var j = JsonDocument.Parse(await File.ReadAllTextAsync(p)); return j.RootElement.GetProperty("count").GetInt32() == count; } catch (IOException) { return false; } catch (JsonException) { return false; } }, 40);
                var activeIds = new List<Guid>();
                await using var app = await ApiAsync(native: true, simulator: source, configureTestServices: services =>
                {
                    ConfigureUploadEndpoint(services, remote); // Owned loopback 503, no external image upload.
                    services.PostConfigure<MonitoringOptions>(o => { o.WorkerTimeoutSeconds = 15; o.InferenceProviders = "CPUExecutionProvider"; });
                });
                var state = app.Services.GetRequiredService<CameraAnalysisState>();
                var frames = app.Services.GetRequiredService<SmartPool.Application.Interfaces.Services.ICameraFrameSource>();
                var settings = app.Services.GetRequiredService<IOptions<MonitoringOptions>>().Value;
                var risk = app.Services.GetRequiredService<IOptions<RiskOptions>>().Value;
                using var http = new HttpClient { BaseAddress = new(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(30) };
                var token = await TokenAsync(app, "ADMIN");
                http.DefaultRequestHeaders.Authorization = new("Bearer", token);
                var hub = await HubProbe.ConnectAsync(app.Urls.Single(), token);
                using var heartbeatStop = new CancellationTokenSource();
                var heartbeat = Task.Run(async () =>
                {
                    try { while (true) { await Task.Delay(10000, heartbeatStop.Token); await hub.InvokeAsync("UnsubscribeCameraAnalysis", cameraId); } }
                    catch (OperationCanceledException) when (heartbeatStop.IsCancellationRequested) { }
                });
                void OnFrame(Guid id, DateTimeOffset time, byte[] jpeg)
                {
                    completedFrames.AddOrUpdate(id, 1, (_, value) => value + 1);
                    if (duration > 600)
                    {
                        var second = (long)monitor.Elapsed.TotalSeconds;
                        if (sampledSecond.GetValueOrDefault(id, -1) == second) return;
                        sampledSecond[id] = second;
                    }
                    var m = state.Get(id);
                    if (m.FrameId != null)
                    {
                        var item = new { cameraCount = count, monotonicSeconds = monitor.Elapsed.TotalSeconds, measuredUtc = DateTimeOffset.UtcNow, metadata = m };
                        observations.Enqueue(item);
                        if (longTelemetry != null)
                        {
                            lock (longTelemetryGate) longTelemetry.WriteLine(JsonSerializer.Serialize(item, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
                            while (observations.Count > 8192) observations.TryDequeue(out _);
                        }
                    }
                }
                state.FrameReady += OnFrame;
                try
                {
                    foreach (var index in Enumerable.Range(1, count))
                    {
                        using var created = await http.PostAsJsonAsync("/api/equipments", new { name = $"AI NFR {count}-{index}", category = "Camera", location = "Isolated NFR laboratory",
                            cameraConnection = new { protocol = "RTSP", streamUrl = new Uri(source, "nfr" + index).AbsoluteUri } });
                        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
                        using var body = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
                        activeIds.Add(body.RootElement.GetProperty("id").GetGuid());
                    }
                    var expectedActive = Math.Min(count, settings.MaxLiveCameras);
                    await EventuallyAsync(() => Task.FromResult(activeIds.Count(id => state.Get(id).FrameId != null) >= expectedActive), 100);
                    // Separate warm-up from steady-state records by explicit monotonic boundaries.
                    await Task.Delay(5000);
                    var started = monitor.Elapsed.TotalSeconds;
                    var frameCountsAtStart = activeIds.ToDictionary(id => id, id => completedFrames.GetValueOrDefault(id));
                    await Task.Delay(TimeSpan.FromSeconds(duration));
                    var ended = monitor.Elapsed.TotalSeconds;
                    var frameCountsAtEnd = activeIds.ToDictionary(id => id, id => completedFrames.GetValueOrDefault(id));
                    var connected = activeIds.Where(id => state.Get(id).FrameId != null).ToArray();
                    checks.Add(new { name = "Configured camera admission limit", count, expectedActive, actualActive = connected.Length, passed = connected.Length == expectedActive });
                    Assert.Equal(expectedActive, connected.Length);
                    await using var db = new SmartPoolDbContext(options);
                    await db.Database.OpenConnectionAsync();
                    loadResults.Add(new { requestedCameras = count, configuredMaximum = settings.MaxLiveCameras, activeCameras = connected.Length,
                        startedMonotonicSeconds = started, endedMonotonicSeconds = ended, riskOptions = risk.Clone(),
                        pendingSnapshots = app.Services.GetRequiredService<AlertSnapshotQueue>().PendingFiles().Count(),
                        persistedWarnings = await db.Warnings.CountAsync(), incidents = await db.Incidents.CountAsync(),
                        cameraIds = activeIds, databaseVersion = db.Database.GetDbConnection().ServerVersion,
                        actualFrameCompletions = activeIds.ToDictionary(id => id, id => frameCountsAtEnd[id] - frameCountsAtStart[id]),
                        stage = "unlabelled real-model smoke; Cloudinary endpoint deliberately returns 503" });
                    await SaveAsync();
                    if (count == 2)
                    {
                        var victim = activeIds[0]; var healthy = activeIds[1]; var downtime = Stopwatch.StartNew();
                        await ControlSimulator("stop");
                        await EventuallyAsync(() => Task.FromResult(state.Get(victim).FrameId == null), 40);
                        var beforeHealthy = completedFrames.GetValueOrDefault(healthy);
                        await EventuallyAsync(() => Task.FromResult(completedFrames.GetValueOrDefault(healthy) > beforeHealthy), 15);
                        checks.Add(new { name = "Second camera continues while first RTSP publisher is stopped", passed = true });
                        var recoveryClock = Stopwatch.StartNew();
                        await ControlSimulator("start");
                        await EventuallyAsync(() => Task.FromResult(state.Get(victim).FrameId != null), 60);
                        recoveries.Add(new { scenario = "rtsp-disconnect", recovered = true, elapsedSeconds = recoveryClock.Elapsed.TotalSeconds,
                            downtimeSeconds = downtime.Elapsed.TotalSeconds, timeoutSeconds = 60, level = "Owned RTSP publisher stopped/restarted; real backend and model; healthy second camera verified" });
                        foreach (var fps in new[] { 5, 25 })
                        {
                            await ControlSimulator("restart_fps", fps);
                            // MediaMTX may preserve a reader RTSP session across a publisher change.
                            // Require sustained fresh completions, not a particular session-ID policy.
                            var readyDeadline = Stopwatch.StartNew(); var consecutiveFresh = 0;
                            while (readyDeadline.Elapsed < TimeSpan.FromSeconds(60) && consecutiveFresh < 3)
                            {
                                var previous = completedFrames.GetValueOrDefault(victim);
                                await Task.Delay(1000);
                                consecutiveFresh = state.Get(victim).FrameId != null && completedFrames.GetValueOrDefault(victim) > previous ? consecutiveFresh + 1 : 0;
                            }
                            Assert.Equal(3, consecutiveFresh);
                            var before = completedFrames.GetValueOrDefault(victim); var clock = Stopwatch.StartNew();
                            await Task.Delay(5000);
                            var completed = completedFrames.GetValueOrDefault(victim) - before;
                            rateChanges.Add(new { configuredPublisherFps = fps, observedInferenceFps = completed / clock.Elapsed.TotalSeconds,
                                actualWindowSeconds = clock.Elapsed.TotalSeconds, completedFrames = completed, cameraId = victim });
                            Assert.True(completed > 0, "Actual inference must continue after source FPS changes.");
                        }
                        await ControlSimulator("restart_fps", 15); // Restore baseline before later camera-load levels.
                    }
                    if (count == 1 && duration <= 120)
                    {
                        // Child PID selection is checked by psutil against THIS test host's parentage.
                        foreach (var mode in new[] { "crash", "hang" })
                        {
                            var id = connected[0]; var before = state.Get(id).TrackingSession;
                            var clock = Stopwatch.StartNew();
                            var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("SMARTPOOL_SAFETY_TEST_PYTHON")!) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                            foreach (var arg in new[] { Path.Combine(RepositoryRoot(), "backend/tests/system/ai-nfr/faults.py"), "--parent", Environment.ProcessId.ToString(), "--mode", mode }) start.ArgumentList.Add(arg);
                            using var injection = Process.Start(start)!;
                            var log = await injection.StandardOutput.ReadToEndAsync();
                            var error = await injection.StandardError.ReadToEndAsync();
                            await injection.WaitForExitAsync();
                            Assert.True(injection.ExitCode == 0, error);
                            var recovered = false;
                            try { await EventuallyAsync(() => Task.FromResult(state.Get(id).FrameId != null && state.Get(id).TrackingSession != before), 100); recovered = true; }
                            finally { recoveries.Add(new { scenario = mode, recovered, elapsedSeconds = clock.Elapsed.TotalSeconds, injection = JsonSerializer.Deserialize<JsonElement>(log), timeoutSeconds = 15, level = "RTSP / production ONNX worker / risk engine / metadata; loopback storage fault" }); }
                            Assert.True(recovered);
                        }
                        // Same-value updates exercise the actual API without lowering decision thresholds.
                        var thresholds = await http.GetFromJsonAsync<SafetyThresholdsDto>("/api/thresholds/safety-monitoring");
                        var session = state.Get(connected[0]).TrackingSession;
                        using var update = await http.PutAsJsonAsync("/api/thresholds/safety-monitoring", thresholds);
                        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
                        await Task.Delay(1000);
                        checks.Add(new { name = "Threshold update preserves worker session", passed = session == state.Get(connected[0]).TrackingSession });
                        Assert.Equal(session, state.Get(connected[0]).TrackingSession);
                        // Controlled fault-boundary risk: never included in model accuracy calculations.
                        var jpeg = frames.Capture(connected[0])!.Jpeg;
                        var pending = app.Services.GetRequiredService<AlertSnapshotQueue>();
                        Assert.True(await pending.StageAsync(Event(episode: "nfr-controlled-storage-fault") with { CameraId = connected[0], ImageUrl = null }, jpeg, default, renderedJpeg: jpeg));
                        await EventuallyAsync(async () => { foreach (var path in pending.PendingFiles()) if ((await pending.ReadAsync(path, default)).Attempts > 0) return true; return false; }, 25);
                        var oldFrame = state.Get(connected[0]).FrameId;
                        await EventuallyAsync(() => Task.FromResult(state.Get(connected[0]).FrameId != oldFrame), 15);
                        checks.Add(new { name = "Real inference continues during owned snapshot HTTP 503", passed = true, controlledRisk = true });
                        // Real frontend and WebRTC. Test script observes, never mocks API or SignalR.
                        var browser = new ProcessStartInfo("node") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
                        browser.ArgumentList.Add(Path.Combine(RepositoryRoot(), "backend/tests/system/ai-nfr/browser.mjs"));
                        using var page = Process.Start(browser)!;
                        var stdout = page.StandardOutput.ReadToEndAsync(); var stderr = page.StandardError.ReadToEndAsync();
                        await page.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { root = RepositoryRoot(), apiBase = app.Urls.Single(), token, userId = apiUserIds["ADMIN"], output, cameraId = connected[0] })); page.StandardInput.Close();
                        await page.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(2));
                        checks.Add(new { name = "Real frontend WebRTC observation", passed = page.ExitCode == 0, stdout = await stdout, stderr = await stderr });
                        Assert.True(page.ExitCode == 0, await stderr);
                    }
                }
                catch (Exception error)
                {
                    phaseFailures.Add(new { offeredCameras = count, error = error.GetType().Name, message = error.Message });
                }
                finally
                {
                    state.FrameReady -= OnFrame;
                    heartbeatStop.Cancel();
                    await heartbeat;
                    await hub.DisposeAsync(); // Dispose the client before stopping its server.
                    await app.StopAsync();
                    // Remove only this fixture's rows, after all workers are stopped.
                    await using var cleanup = new SmartPoolDbContext(options);
                    await cleanup.Equipments.Where(e => activeIds.Contains(e.Id)).ExecuteUpdateAsync(x => x.SetProperty(e => e.IsDeleted, true));
                    await SaveAsync();
                }
            }
            Assert.Empty(phaseFailures); // Preserve failures while allowing independent load levels to execute.
        }
        finally { await SaveAsync(); await remote.StopAsync(); }
        async Task SaveAsync() => await File.WriteAllTextAsync(Path.Combine(output, "pipeline.json"), JsonSerializer.Serialize(new { startedUtc = origin, completedUtc = DateTimeOffset.UtcNow,
            durationSeconds = monitor.Elapsed.TotalSeconds, measurementClock = "Stopwatch monotonic; UTC for local cross-process correlation", databaseIsolation = "smartpool_test_<random GUID>; actual migrations; dropped by fixture",
            storage = "Owned loopback HTTP 503 fault. Remote Cloudinary not tested.", telemetry = duration > 600 ? [] : observations.ToArray(),
            telemetryFile = duration > 600 ? "endurance-frame-samples.jsonl" : null,
            telemetrySamplingSeconds = duration > 600 ? 1 : 0, completedFrameCountersAreUnsampled = true,
            loads = loadResults, recoveries, checks, rateChanges, phaseFailures }, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
        async Task ControlSimulator(string action, int? fps = null)
        {
            var requestId = Guid.NewGuid().ToString("N");
            await File.WriteAllTextAsync(Path.Combine(output, "simulator-control.json"), JsonSerializer.Serialize(new { requestId, action, camera = 1, fps }));
            await EventuallyAsync(async () => { var p = Path.Combine(output, "simulator-control-result.json"); if (!File.Exists(p)) return false; try { using var j = JsonDocument.Parse(await File.ReadAllTextAsync(p)); return j.RootElement.GetProperty("requestId").GetString() == requestId && j.RootElement.GetProperty("success").GetBoolean(); } catch (IOException) { return false; } catch (JsonException) { return false; } }, 30);
        }
    }
}

public sealed class AiNfrFactAttribute : FactAttribute
{
    public AiNfrFactAttribute() { if (Environment.GetEnvironmentVariable("SMARTPOOL_AI_NFR_OUTPUT") is not { Length: > 0 }) Skip = "Opt-in AI NFR runner owns simulator, output and isolated test database configuration."; }
}
