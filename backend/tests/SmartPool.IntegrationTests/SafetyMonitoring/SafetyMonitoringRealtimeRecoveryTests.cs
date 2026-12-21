using System.Net;
using Microsoft.Extensions.DependencyInjection;
using SmartPool.Application.Features.SafetyMonitoring;
using SmartPool.Application.Interfaces.Services;

namespace SmartPool.IntegrationTests.SafetyMonitoring;

public sealed partial class SafetyMonitoringTests
{
    [Fact(DisplayName = "RT-ST-001-01 | RealHub_RejectsAnonymousAndSalesSubscriptions_AndRequiresResubscriptionAfterReconnect"), Trait("PlanId", "RT-01"), Trait("PlanId", "CAM-10")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "RT-ST-001-01")]
    public async Task RealHub_RejectsAnonymousAndSalesSubscriptions_AndRequiresResubscriptionAfterReconnect()
    {
        await using var app = await ApiAsync();
        try
        {
            using var http = new HttpClient
            {
                BaseAddress = new(app.Urls.Single())
            };
            Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsync("/hubs/notifications/negotiate?negotiateVersion=1", null)).StatusCode);
            http.DefaultRequestHeaders.Authorization = new("Bearer", "invalid-fixture-token");
            Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsync("/hubs/notifications/negotiate?negotiateVersion=1", null)).StatusCode);
            var adminToken = await TokenAsync(app, "ADMIN");
            await using var sales = await HubProbe.ConnectAsync(app.Urls.Single(), await TokenAsync(app, "SALES"));
            Assert.True((await sales.InvokeAsync("SubscribeCameraAnalysis", cameraId)).TryGetProperty("error", out _));
            await using (var original = await HubProbe.ConnectAsync(app.Urls.Single(), adminToken))
            {
                Assert.False((await original.InvokeAsync("SubscribeCameraAnalysis", cameraId)).TryGetProperty("error", out _));
                using var scope = app.Services.CreateScope();
                await scope.ServiceProvider.GetRequiredService<INotificationService>().SendToGroupAsync($"camera-analysis_{cameraId:N}", "camera_analysis", new { cameraId, frameId = "before-reconnect" });
                Assert.Equal("before-reconnect", (await original.EventAsync("camera_analysis")).GetProperty("frameId").GetString());
            }

            await using var reconnected = await HubProbe.ConnectAsync(app.Urls.Single(), adminToken);
            // Invocation completion ensures that the replacement connection is registered.
            await reconnected.InvokeAsync("UnsubscribeCameraAnalysis", cameraId);
            using (var scope = app.Services.CreateScope())
                await scope.ServiceProvider.GetRequiredService<INotificationService>().SendToGroupAsync($"camera-analysis_{cameraId:N}", "camera_analysis", new { cameraId, frameId = "not-subscribed" });
            await Task.Delay(300);
            Assert.DoesNotContain(reconnected.Events, x => x.Target == "camera_analysis");
            await reconnected.InvokeAsync("SubscribeCameraAnalysis", cameraId);
            using (var scope = app.Services.CreateScope())
            {
                var notifications = scope.ServiceProvider.GetRequiredService<INotificationService>();
                await notifications.SendToGroupAsync($"camera-analysis_{cameraId:N}", "camera_analysis", new { cameraId, frameId = "after-reconnect" });
                var service = scope.ServiceProvider.GetRequiredService<ISafetyMonitoringService>();
                await service.RecordAsync(Event(), default);
            }

            Assert.Equal("after-reconnect", (await reconnected.EventAsync("camera_analysis")).GetProperty("frameId").GetString());
            await reconnected.EventAsync("alert_created");
            await Task.Delay(300);
            Assert.DoesNotContain(sales.Events, x => x.Target is "camera_analysis" or "alert_created");
        }
        finally
        {
            await app.StopAsync();
        }
    }
}
