using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using SmartPool.API.Authorization;
using SmartPool.Application.Features.SafetyMonitoring;
using SmartPool.Application.Interfaces.Services;
using SmartPool.Infrastructure.SafetyMonitoring;
using SmartPool.Infrastructure.Persistence.DbContext;
using SmartPool.IntegrationTests.ManageEquipments;

namespace SmartPool.IntegrationTests.SafetyMonitoring;

public sealed partial class SafetyMonitoringTests
{
    [SafetyReportBrowserFact(DisplayName = "RT-AT-001-01-01 | LiveRisk_OperatorAndNonOperatorSessions_ReceiveOnlyAuthorizedPopups")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Acceptance")]
    [Trait("TestCaseId", "RT-AT-001-01-01")]
    [Trait("PlanId", "UI-01")]
    public async Task LiveRisk_OperatorAndNonOperatorSessions_ReceiveOnlyAuthorizedPopups() => await RunBrowserEdgeScenarioAsync(false, scenario: "roles");

    [SafetyReportBrowserFact(DisplayName = "RT-AT-001-01-02 | LiveRisk_DelayedWarningResponse_PreservesCriticalEscalation")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "System")]
    [Trait("TestCaseId", "RT-AT-001-01-02")]
    [Trait("PlanId", "UI-01")]
    public async Task LiveRisk_DelayedWarningResponse_PreservesCriticalEscalation() => await RunBrowserEdgeScenarioAsync(false, scenario: "stale-http");

    [SafetyReportBrowserFact(DisplayName = "RT-AT-001-01-03 | LiveRisk_RefreshedThenSilent_UsesTenSecondFallbackExpiry")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "System")]
    [Trait("TestCaseId", "RT-AT-001-01-03")]
    [Trait("PlanId", "UI-02")]
    public async Task LiveRisk_RefreshedThenSilent_UsesTenSecondFallbackExpiry() => await RunBrowserEdgeScenarioAsync(false, scenario: "expiry");

    [SafetyReportBrowserFact(DisplayName = "RT-AT-001-01-04 | LiveRisk_AnotherOperatorViewsCamera_PreservesSharedAlertAndLivePixels")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "System")]
    [Trait("TestCaseId", "RT-AT-001-01-04")]
    [Trait("PlanId", "UI-03")]
    [Trait("PlanId", "UI-04")]
    public async Task LiveRisk_AnotherOperatorViewsCamera_PreservesSharedAlertAndLivePixels() => await RunBrowserEdgeScenarioAsync(false, scenario: "co-view");

    [SafetyReportBrowserFact(DisplayName = "RT-AT-001-01-05 | AcknowledgedIncident_RebroadcastAfterRemount_DoesNotRepeatSpeech")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-65")]
    [Trait("TestLevel", "System")]
    [Trait("TestCaseId", "RT-AT-001-01-05")]
    [Trait("PlanId", "UI-06")]
    public async Task AcknowledgedIncident_RebroadcastAfterRemount_DoesNotRepeatSpeech() => await RunBrowserEdgeScenarioAsync(false, scenario: "speech");

    [SafetyReportBrowserFact(DisplayName = "RT-AT-001-01-06 | AcknowledgeIncident_WithoutSpeechApi_StillCommits")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-65")]
    [Trait("TestLevel", "System")]
    [Trait("TestCaseId", "RT-AT-001-01-06")]
    [Trait("PlanId", "UI-06")]
    public async Task AcknowledgeIncident_WithoutSpeechApi_StillCommits() => await RunBrowserEdgeScenarioAsync(false, scenario: "no-speech");

    [SafetyReportBrowserFact(DisplayName = "RT-AT-001-01-07 | LiveRisk_HubUnavailable_RecoversByPollingAndRequiresSeverityReview")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "System")]
    [Trait("TestCaseId", "RT-AT-001-01-07")]
    [Trait("PlanId", "RT-02")]
    public async Task LiveRisk_HubUnavailable_RecoversByPollingAndRequiresSeverityReview() => await RunBrowserEdgeScenarioAsync(false, scenario: "reconnect");

    [SafetyReportBrowserFact(DisplayName = "RT-AT-001-01-08 | CameraView_LogoutThenLogin_ReleasesViewAndResubscribes")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "System")]
    [Trait("TestCaseId", "RT-AT-001-01-08")]
    [Trait("PlanId", "UI-05")]
    public async Task CameraView_LogoutThenLogin_ReleasesViewAndResubscribes() => await RunBrowserEdgeScenarioAsync(false, scenario: "logout");

    [SafetyReportBrowserFact(DisplayName = "RT-AT-001-01-09 | ManualRescue_HttpAndHubEcho_StartsOneAlarmAndTimesOut")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-66")]
    [Trait("TestLevel", "System")]
    [Trait("TestCaseId", "RT-AT-001-01-09")]
    [Trait("PlanId", "MAN-04")]
    public async Task ManualRescue_HttpAndHubEcho_StartsOneAlarmAndTimesOut() => await RunBrowserEdgeScenarioAsync(false, scenario: "manual-timeout");

    [SafetyReportBrowserFact(DisplayName = "RT-AT-001-01-10 | ManualRescue_NetworkUnavailable_ShowsUnsavedAlarmAndAllowsStop")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-66")]
    [Trait("TestLevel", "Acceptance")]
    [Trait("TestCaseId", "RT-AT-001-01-10")]
    [Trait("PlanId", "MAN-04")]
    public async Task ManualRescue_NetworkUnavailable_ShowsUnsavedAlarmAndAllowsStop() => await RunBrowserEdgeScenarioAsync(false, scenario: "manual-network");

    [SafetyReportBrowserFact(DisplayName = "CAM-AT-001-01 | RealBrowser_OverlayMetadata_UsesDecodedRtpAndRejectsStaleSessionGeometry")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "System")]
    [Trait("TestCaseId", "CAM-AT-001-01")]
    public async Task RealBrowser_OverlayMetadata_UsesDecodedRtpAndRejectsStaleSessionGeometry() => await RunBrowserEdgeScenarioAsync(true);

    [SafetyReportBrowserFact(DisplayName = "MSA-AL-AT-002-01 | RealBrowser_AlertList_ActionsFollowOwnLiveEpisode_AfterPopupDismissal")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "System")]
    [Trait("TestCaseId", "MSA-AL-AT-002-01")]
    public async Task RealBrowser_AlertList_ActionsFollowOwnLiveEpisode_AfterPopupDismissal() => await RunBrowserEdgeScenarioAsync(false, listActionsOnly: true);

    private async Task RunBrowserEdgeScenarioAsync(bool overlayOnly, bool listActionsOnly = false, string? scenario = null)
    {
        await using var source = await LocalRtspCamera.StartAsync(CameraTestEnvironment.GetRequiredFfmpeg());
        source.UseRealtimeClock = true;
        var liveId = cameraId;
        RecordRiskCommand? currentRisk = null;
        await using var app = await ApiAsync(simulator: new Uri(source.Url), configureTestServices: services => {
            // Substitute inference, retaining the real analysis state, expiry
            // worker, HTTP reader, broadcaster and PostgreSQL persistence.
            foreach (var descriptor in services.Where(x => x.ServiceType == typeof(IHostedService)
                && x.ImplementationType == typeof(LiveMonitoringWorker)).ToArray()) services.Remove(descriptor);
            services.PostConfigure<MonitoringOptions>(settings => {
                settings.Enabled = true;
                settings.PythonPath = settings.WorkerPath = settings.ModelPath = typeof(CameraAnalysisState).Assembly.Location;
            });
        }, configureTestRoutes: host => {
            host.MapPost("/test/edge/risk/{severity}", async (string severity, string episode, ISafetyMonitoringService service, CameraAnalysisState state) => {
                var command = Event(severity, episode: episode) with { CameraId = liveId };
                state.Set(liveId, Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow, [command.Decision],
                    [0xff, 0xd8, 0xff, 0xd9], activeRiskTrackIds: [command.Decision.TrackId]);
                var result = await service.RecordAsync(command, default);
                currentRisk = command;
                return result;
            })
                .RequireAuthorization(AuthorizationPolicies.SafetyOperators);
            host.MapPost("/test/edge/camera/{kind}", async (string kind, INotificationService notifications, CameraAnalysisState state) => {
                var now = DateTimeOffset.UtcNow;
                RiskDecision[] risks = (kind is "present" or "new-episode" or "other-track") && currentRisk != null
                    ? [currentRisk.Decision with {
                        Episode = kind == "new-episode" ? "new-unrelated-episode" : currentRisk.Decision.Episode,
                        TrackId = kind == "other-track" ? "different-track" : currentRisk.Decision.TrackId }] : [];
                var metadata = new CameraAnalysisDto(kind == "offline" ? "CameraOffline" : "Connected",
                    Guid.NewGuid().ToString("N"), now, now, risks) {
                    CameraId = kind == "other" ? Guid.NewGuid() : liveId,
                    ActiveRiskTrackIds = risks.Select(risk => risk.TrackId).ToArray(), DisplayRisks = risks };
                if (metadata.CameraId == liveId) {
                    if (kind == "offline") state.Remove(liveId);
                    else state.Set(liveId, metadata.FrameId!, now, risks, [0xff, 0xd8, 0xff, 0xd9],
                        activeRiskTrackIds: metadata.ActiveRiskTrackIds, displayRisks: risks);
                }
                await notifications.SendToGroupAsync($"camera-analysis_{liveId:N}", "camera_analysis", metadata);
                return Results.Ok();
            }).RequireAuthorization(AuthorizationPolicies.SafetyOperators);
            host.MapPost("/test/edge/rebroadcast/{id:guid}/{eventName}", async (Guid id, string eventName, ISafetyMonitoringService service, INotificationService notifications) => {
                if (eventName is not ("alert_updated" or "incident_created")) return Results.BadRequest();
                await notifications.SendToGroupAsync("safety-operators", eventName, await service.GetAsync(id, userId, true, default)); return Results.Ok();
            }).RequireAuthorization(AuthorizationPolicies.SafetyOperators);
            host.MapPost("/test/edge/image/{id:guid}", async (Guid id, ISafetyMonitoringService service) => {
                await service.CompleteSnapshotAsync(id, "https://example.test/updated-image.jpg", default); return Results.Ok();
            }).RequireAuthorization(AuthorizationPolicies.SafetyOperators);
            host.MapPost("/test/edge/overlay/{mode}", async (string mode, ICameraFrameSource frames, INotificationService notifications) => {
                CameraCapturedFrame? frame = null;
                for (var attempt = 0; attempt < 30 && frame == null; attempt++) { frame = frames.Capture(liveId); if (frame == null) await Task.Delay(100); }
                if (frame?.RtpTimestamp == null) return Results.StatusCode(503);
                var now = DateTimeOffset.UtcNow;
                RiskDecision[] risks = mode == "reset" ? [] : [new("overlay-track", "overlay-fixture", "CRITICAL", .9, 5, [.1, .1, .4, .5])];
                var metadata = new CameraAnalysisDto("Connected", frame.FrameId, mode == "stale" ? frame.CapturedAt.AddSeconds(-3) : frame.CapturedAt, now, risks,
                    Detections: [new("overlay-track", "drowning", .9, [.1, .1, .4, .5])]) {
                    CameraId = liveId, TrackingSession = mode == "reset" ? "new-overlay-session" : "overlay-session",
                    RtpTimestamp = mode == "wrong-rtp" ? unchecked(frame.RtpTimestamp.Value + 9000000) : frame.RtpTimestamp,
                    ActiveRiskTrackIds = mode == "reset" ? [] : ["overlay-track"], DisplayRisks = risks };
                await notifications.SendToGroupAsync($"camera-analysis_{liveId:N}", "camera_analysis", metadata);
                return Results.Ok(new { frame.FrameId, metadata.RtpTimestamp });
            }).RequireAuthorization(AuthorizationPolicies.SafetyOperators);
        });
        try {
            var identities = new Dictionary<string, object>();
            foreach (var role in new[] { "ADMIN", "LIFEGUARD", "CUSTOMER", "SALES" }) {
                var token = await TokenAsync(app, role); identities[role] = new { token, id = apiUserIds[role] };
            }
            using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
            http.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "ADMIN"));
            var created = await http.PostAsJsonAsync("/api/equipments", new { name = "Browser edge camera", category = "Camera", location = "Browser Edge Pool", cameraConnection = new { protocol = "RTSP", streamUrl = source.Url } });
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            using var camera = JsonDocument.Parse(await created.Content.ReadAsStringAsync()); liveId = camera.RootElement.GetProperty("id").GetGuid();
            var output = Path.Combine(Environment.GetEnvironmentVariable("SMARTPOOL_SAFETY_REPORT_ARTIFACTS")!, listActionsOnly ? "list-browser" : overlayOnly ? "overlay-browser" : scenario ?? "edge-browser"); Directory.CreateDirectory(output);
            var start = new ProcessStartInfo("node") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
            start.ArgumentList.Add(Path.Combine(RepositoryRoot(), "backend/tests/SmartPool.IntegrationTests/SafetyMonitoring/Browser/safety-browser-edges.mjs"));
            using var child = Process.Start(start)!;
            var stdout = child.StandardOutput.ReadToEndAsync(); var stderr = child.StandardError.ReadToEndAsync();
            await child.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { apiBase = app.Urls.Single(), identities, root = RepositoryRoot(), output, cameraId = liveId, overlayOnly, listActionsOnly, scenario })); child.StandardInput.Close();
            try { await child.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(7)); }
            catch { try { if (!child.HasExited) child.Kill(true); } catch (InvalidOperationException) { } throw; }
            var log = Regex.Replace(await stdout + await stderr, @"eyJ[A-Za-z0-9_-]{15,}\.[A-Za-z0-9_-]{15,}\.[A-Za-z0-9_-]{15,}", "[REDACTED_TEST_JWT]");
            await File.WriteAllTextAsync(Path.Combine(output, "runner.log"), log);
            Assert.True(child.ExitCode == 0, log);
            using var result = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(output, "checks.json")));
            await using var verify = new SmartPoolDbContext(options);
            foreach (var id in result.RootElement.GetProperty("cancelIds").EnumerateArray()) {
                var warning = await verify.Warnings.AsNoTracking().SingleAsync(x => x.Id == id.GetGuid()); Assert.Equal("CANCELLED", warning.Status);
                Assert.False(await verify.Incidents.AnyAsync(x => x.WarningId == warning.Id));
            }
            foreach (var id in result.RootElement.GetProperty("ackIds").EnumerateArray())
                Assert.Equal(1, await verify.Incidents.CountAsync(x => x.WarningId == id.GetGuid()));
            Assert.Equal(result.RootElement.GetProperty("ackIds").GetArrayLength() + (scenario == "manual-timeout" ? 1 : 0), await verify.Incidents.CountAsync());
            if (scenario == "manual-timeout") Assert.Equal("Pending", (await verify.Incidents.AsNoTracking().SingleAsync(x => x.WarningId == null)).Status);
        } finally { await app.StopAsync(); }
    }
}
