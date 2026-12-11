using System.Diagnostics;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using SmartPool.API.Authorization;
using SmartPool.Application.Features.SafetyMonitoring;
using SmartPool.Application.Interfaces.Services;
using SmartPool.Infrastructure.Persistence.DbContext;
using SmartPool.Infrastructure.SafetyMonitoring;

namespace SmartPool.IntegrationTests.SafetyMonitoring;

public sealed partial class SafetyMonitoringTests
{
    [SafetyReportBrowserFact(DisplayName = "RT-AT-002-01-01 | SafetyOperator_ReviewsEscalatedLiveAlert_CreatesOneIncidentAndAnnouncement")]
    [Trait("SafetyScope", "true")]
    [Trait("TestLevel", "Acceptance")]
    [Trait("TestCaseId", "RT-AT-002-01-01")]
    [Trait("PlanId", "UI-01")]
    [Trait("PlanId", "UI-02")]
    [Trait("PlanId", "UI-03")]
    [Trait("PlanId", "UI-06")]
    public async Task SafetyOperator_ReviewsEscalatedLiveAlert_CreatesOneIncidentAndAnnouncement() => await RunCoreSafetyScenarioAsync("popup-lifecycle");

    [SafetyReportBrowserFact(DisplayName = "RT-AT-002-01-02 | Lifeguard_CancelsManualRescueConfirmation_SendsNoActivation")]
    [Trait("SafetyScope", "true")]
    [Trait("TestLevel", "Acceptance")]
    [Trait("TestCaseId", "RT-AT-002-01-02")]
    [Trait("PlanId", "MAN-04")]
    public async Task Lifeguard_CancelsManualRescueConfirmation_SendsNoActivation() => await RunCoreSafetyScenarioAsync("manual-cancel");

    [SafetyReportBrowserFact(DisplayName = "RT-AT-002-01-03 | Lifeguard_ConfirmsAndStopsManualRescue_KeepsIncidentPending")]
    [Trait("SafetyScope", "true")]
    [Trait("TestLevel", "Acceptance")]
    [Trait("TestCaseId", "RT-AT-002-01-03")]
    [Trait("PlanId", "MAN-04")]
    public async Task Lifeguard_ConfirmsAndStopsManualRescue_KeepsIncidentPending() => await RunCoreSafetyScenarioAsync("manual-confirm");

    [SafetyReportBrowserFact(DisplayName = "RT-AT-002-01-04 | SafetyOperator_SwitchesToCustomer_CannotReceiveOrReadAiAlerts")]
    [Trait("SafetyScope", "true")]
    [Trait("TestLevel", "Acceptance")]
    [Trait("TestCaseId", "RT-AT-002-01-04")]
    [Trait("PlanId", "UI-05")]
    public async Task SafetyOperator_SwitchesToCustomer_CannotReceiveOrReadAiAlerts() => await RunCoreSafetyScenarioAsync("identity-switch");

    private async Task RunCoreSafetyScenarioAsync(string scenario)
    {
        await using var app = await ApiAsync(configureTestServices: services =>
        {
            services.RemoveAll<ICameraService>();
            services.AddSingleton<ICameraService>(new ControlledCameraStatus { State = "Connected" });
            foreach (var descriptor in services.Where(x => x.ServiceType == typeof(IHostedService)
                && x.ImplementationType == typeof(LiveMonitoringWorker)).ToArray()) services.Remove(descriptor);
            services.PostConfigure<MonitoringOptions>(settings =>
            {
                settings.Enabled = true;
                settings.PythonPath = settings.WorkerPath = settings.ModelPath = typeof(CameraAnalysisState).Assembly.Location;
            });
        }, configureTestRoutes: application =>
        {
            // Test host only. These routes do not exist in production, and require real operator JWTs.
            application.MapPost("/test/safety/risk/{severity}", async (string severity, string? episode,
                ISafetyMonitoringService service, CameraAnalysisState state) =>
            {
                var command = Event(severity, episode: episode);
                var result = await service.RecordAsync(command, default);
                state.Set(cameraId, Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow, [command.Decision],
                    [0xff, 0xd8, 0xff, 0xd9], activeRiskTrackIds: [command.Decision.TrackId]);
                return result;
            }).RequireAuthorization(AuthorizationPolicies.SafetyOperators);
            application.MapPost("/test/safety/clear", async (INotificationService notifications, CameraAnalysisState state) =>
            {
                // The real expiry worker consumes this same state and persists CANCELLED.
                state.Set(cameraId, Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow, [],
                    [0xff, 0xd8, 0xff, 0xd9], activeRiskTrackIds: []);
                await notifications.SendToGroupAsync($"camera-analysis_{cameraId:N}", "camera_analysis", new { cameraId, state = "Connected", risks = Array.Empty<object>(), activeRiskTrackIds = Array.Empty<string>() });
                return Results.Ok();
            }).RequireAuthorization(AuthorizationPolicies.SafetyOperators);
        });
        try
        {
            var output = Path.Combine(Path.GetFullPath(Environment.GetEnvironmentVariable("SMARTPOOL_SAFETY_REPORT_ARTIFACTS") ?? Path.Combine(RepositoryRoot(), "artifacts/safety-monitoring-tests/browser")), "core-" + scenario);
            Directory.CreateDirectory(output);
            var start = new ProcessStartInfo("node")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            start.ArgumentList.Add(Path.Combine(RepositoryRoot(), "backend/tests/SmartPool.IntegrationTests/SafetyMonitoring/Browser/safety-browser-acceptance.mjs"));
            using var child = Process.Start(start)!;
            var stdout = child.StandardOutput.ReadToEndAsync();
            var stderr = child.StandardError.ReadToEndAsync();
            var guardToken = await TokenAsync(app, "LIFEGUARD");
            var customerToken = await TokenAsync(app, "CUSTOMER");
            await child.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { apiBase = app.Urls.Single(), token = guardToken, customerToken, customerId = apiUserIds["CUSTOMER"], userId = apiUserIds["LIFEGUARD"], root = RepositoryRoot(), output, cameraId, scenario }));
            child.StandardInput.Close();
            try
            {
                await child.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(3));
            }
            catch
            {
                try
                {
                    if (!child.HasExited)
                        child.Kill(true);
                }
                catch (InvalidOperationException)
                {
                }

                throw;
            }

            var log = await stdout + await stderr;
            await File.WriteAllTextAsync(Path.Combine(output, "browser-runner.log"), log);
            Assert.True(child.ExitCode == 0, log);
            await using var verify = new SmartPoolDbContext(options);
            if (scenario == "popup-lifecycle") {
                var warning = await verify.Warnings.AsNoTracking().SingleAsync(x => x.Status == "ACKNOWLEDGED");
                Assert.Equal("ACKNOWLEDGED", warning.Status);
                Assert.Equal(1, await verify.Incidents.CountAsync());
                Assert.Equal(1, await verify.Incidents.CountAsync(x => x.WarningId == warning.Id));
                var cancelled = await verify.Warnings.AsNoTracking().SingleAsync(x => x.Status == "CANCELLED");
                Assert.Null(cancelled.VerifiedBy);
                Assert.NotNull(cancelled.VerifiedAt);
                Assert.Null(cancelled.IncidentId);
            } else if (scenario == "manual-confirm") {
                var manual = await verify.Incidents.AsNoTracking().SingleAsync(x => x.WarningId == null);
                Assert.Equal("Pending", manual.Status);
                Assert.Equal(1, await verify.Incidents.CountAsync());
            } else {
                Assert.Empty(await verify.Incidents.ToListAsync());
                if (scenario == "manual-cancel") Assert.Empty(await verify.Warnings.ToListAsync());
                else Assert.All(await verify.Warnings.ToListAsync(), warning => Assert.Contains(warning.Status, new[] { "PENDING", "CANCELLED" }));
            }
        }
        finally
        {
            await app.StopAsync();
        }
    }
}

public sealed class SafetyReportBrowserFactAttribute : FactAttribute
{
    public SafetyReportBrowserFactAttribute() {
        if (Environment.GetEnvironmentVariable("SMARTPOOL_SAFETY_REPORT_BROWSER") != "1")
            Skip = "Opt-in: set SMARTPOOL_SAFETY_REPORT_BROWSER=1; requires installed Chrome, Vite and Playwright Core.";
    }
}

// The optional legacy browser harness has its own result instead of silently
// executing inside an unrelated API authentication test.
public sealed class SafetyLegacyUiFactAttribute : FactAttribute
{
    public SafetyLegacyUiFactAttribute()
    {
        var path = Environment.GetEnvironmentVariable("SMARTPOOL_SAFETY_UI_SCRIPT");
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            Skip = "Set SMARTPOOL_SAFETY_UI_SCRIPT to the separately configured legacy browser harness.";
    }
}
