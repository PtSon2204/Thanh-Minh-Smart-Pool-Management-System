using System.Diagnostics;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SmartPool.API.Authorization;
using SmartPool.Application.Features.SafetyMonitoring;
using SmartPool.Application.Interfaces.Services;
using SmartPool.Infrastructure.Persistence.DbContext;

namespace SmartPool.IntegrationTests.SafetyMonitoring;

public sealed partial class SafetyMonitoringTests
{
    [SafetyReportBrowserFact, Trait("TestLevel", "Acceptance"), Trait("PlanId", "UI-01"), Trait("PlanId", "UI-02"), Trait("PlanId", "UI-03"), Trait("PlanId", "UI-05"), Trait("PlanId", "UI-06"), Trait("PlanId", "MAN-04")]
    public async Task RealBrowser_UsesRealHttpHubAndDatabase_ForPopupLifecycleAcknowledgementAndManualRescue()
    {
        await using var app = await ApiAsync(configureTestRoutes: application => {
            // Test host only. These routes do not exist in production, and require real operator JWTs.
            application.MapPost("/test/safety/risk/{severity}", async (string severity, string? episode, ISafetyMonitoringService service) =>
                await service.RecordAsync(Event(severity, episode: episode), default)).RequireAuthorization(AuthorizationPolicies.SafetyOperators);
            application.MapPost("/test/safety/clear", async (INotificationService notifications) => {
                await notifications.SendToGroupAsync($"camera-analysis_{cameraId:N}", "camera_analysis",
                    new { cameraId, state = "Connected", risks = Array.Empty<object>(), activeRiskTrackIds = Array.Empty<string>() });
                return Results.Ok();
            }).RequireAuthorization(AuthorizationPolicies.SafetyOperators);
        });
        try {
            var output = Path.GetFullPath(Environment.GetEnvironmentVariable("SMARTPOOL_SAFETY_REPORT_ARTIFACTS") ?? Path.Combine(RepositoryRoot(), "artifacts/safety-monitoring-tests/browser"));
            Directory.CreateDirectory(output);
            var start = new ProcessStartInfo("node") { UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
            start.ArgumentList.Add(Path.Combine(RepositoryRoot(), "backend/tests/SmartPool.IntegrationTests/SafetyMonitoring/Browser/safety-browser-acceptance.mjs"));
            using var child = Process.Start(start)!;
            var stdout = child.StandardOutput.ReadToEndAsync(); var stderr = child.StandardError.ReadToEndAsync();
            var guardToken = await TokenAsync(app, "LIFEGUARD");
            var customerToken = await TokenAsync(app, "CUSTOMER");
            await child.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new {
                apiBase = app.Urls.Single(), token = guardToken, customerToken, customerId = apiUserIds["CUSTOMER"],
                userId = apiUserIds["LIFEGUARD"], root = RepositoryRoot(), output, cameraId
            }));
            child.StandardInput.Close();
            try { await child.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(3)); }
            catch { try { if (!child.HasExited) child.Kill(true); } catch (InvalidOperationException) { } throw; }
            var log = await stdout + await stderr;
            await File.WriteAllTextAsync(Path.Combine(output, "browser-runner.log"), log);
            Assert.True(child.ExitCode == 0, log);
            await using var verify = new SmartPoolDbContext(options);
            var warning = await verify.Warnings.AsNoTracking().SingleAsync(x => x.Status == "ACKNOWLEDGED");
            Assert.Equal("ACKNOWLEDGED", warning.Status);
            Assert.Equal(2, await verify.Incidents.CountAsync()); // One AI acknowledgement and one manual activation.
            Assert.Equal(1, await verify.Incidents.CountAsync(x => x.WarningId == warning.Id));
            var manual = await verify.Incidents.AsNoTracking().SingleAsync(x => x.WarningId == null);
            Assert.Equal("Pending", manual.Status); // Stop only stops the local announcement.
        } finally { await app.StopAsync(); }
    }
}

public sealed class SafetyReportBrowserFactAttribute : FactAttribute
{
    public SafetyReportBrowserFactAttribute() {
        if (Environment.GetEnvironmentVariable("SMARTPOOL_SAFETY_REPORT_BROWSER") != "1")
            Skip = "Opt-in: set SMARTPOOL_SAFETY_REPORT_BROWSER=1; requires installed Chrome, Vite and Playwright Core.";
    }
}
