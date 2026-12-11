using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SmartPool.Application.Features.SafetyMonitoring;
using SmartPool.Application.Interfaces.Services;
using SmartPool.Infrastructure.Persistence.DbContext;

namespace SmartPool.IntegrationTests.SafetyMonitoring;

public sealed partial class SafetyMonitoringTests
{
    [Fact(DisplayName = "RT-ST-002-01 | RealSignalR_RoutesAiToOperators_ManualToAll_AndAnalysisToAuthorizedSubscribers"), Trait("PlanId", "RT-01"), Trait("PlanId", "MAN-03"), Trait("PlanId", "CAM-10")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-66")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "RT-ST-002-01")]
    public async Task RealSignalR_RoutesAiToOperators_ManualToAll_AndAnalysisToAuthorizedSubscribers()
    {
        await using var app = await ApiAsync();
        try
        {
            await using var admin = await HubProbe.ConnectAsync(app.Urls.Single(), await TokenAsync(app, "ADMIN"));
            await using var guard = await HubProbe.ConnectAsync(app.Urls.Single(), await TokenAsync(app, "LIFEGUARD"));
            await using var customer = await HubProbe.ConnectAsync(app.Urls.Single(), await TokenAsync(app, "CUSTOMER"));
            var invocation = await admin.InvokeAsync("SubscribeCameraAnalysis", cameraId);
            Assert.False(invocation.TryGetProperty("error", out _));
            var denied = await customer.InvokeAsync("SubscribeCameraAnalysis", cameraId);
            Assert.True(denied.TryGetProperty("error", out _));
            var empty = await guard.InvokeAsync("SubscribeCameraAnalysis", Guid.Empty);
            Assert.True(empty.TryGetProperty("error", out _));
            // Invoke completion is also a barrier proving OnConnected/group registration finished.
            await guard.InvokeAsync("UnsubscribeCameraAnalysis", cameraId);
            using (var scope = app.Services.CreateScope())
            {
                var service = scope.ServiceProvider.GetRequiredService<ISafetyMonitoringService>();
                var alert = (await service.RecordAsync(Event(), default)).Alert;
                var a = await admin.EventAsync("alert_created");
                var b = await guard.EventAsync("alert_created");
                Assert.Equal(alert.Id, a.GetProperty("id").GetGuid());
                Assert.Equal(alert.Id, b.GetProperty("id").GetGuid());
                await scope.ServiceProvider.GetRequiredService<INotificationService>().SendToGroupAsync($"camera-analysis_{cameraId:N}", "camera_analysis", new { cameraId, frameId = "transport-frame" });
            }

            var analysis = await admin.EventAsync("camera_analysis");
            Assert.Equal(cameraId, analysis.GetProperty("cameraId").GetGuid());
            Assert.Equal("transport-frame", analysis.GetProperty("frameId").GetString());
            using var http = new HttpClient
            {
                BaseAddress = new(app.Urls.Single())
            };
            http.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "LIFEGUARD"));
            var response = await http.PostAsJsonAsync("/api/safety-alerts/activate", new { zone = "Transport Pool", level = "EMERGENCY" });
            Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var id = body.RootElement.GetProperty("alertId").GetGuid();
            foreach (var probe in new[]
            {
                admin,
                guard,
                customer
            }

            )
                Assert.Equal(id, (await probe.EventAsync("safety_alert")).GetProperty("alertId").GetGuid());
            // Bounded negative window after positive recipients have received their messages.
            await Task.Delay(300);
            Assert.DoesNotContain(customer.Events, x => x.Target == "alert_created" || x.Target == "camera_analysis");
            Assert.DoesNotContain(guard.Events, x => x.Target == "camera_analysis");
            var unsubscribed = await admin.InvokeAsync("UnsubscribeCameraAnalysis", cameraId);
            Assert.False(unsubscribed.TryGetProperty("error", out _));
            await using var verify = new SmartPoolDbContext(options);
            Assert.Equal(1, await verify.Warnings.CountAsync());
            Assert.Equal(1, await verify.Incidents.CountAsync(x => x.Id == id));
        }
        finally
        {
            await app.StopAsync();
        }
    }

    private sealed class HubProbe : IAsyncDisposable
    {
        private readonly ClientWebSocket socket = new();
        private readonly CancellationTokenSource stop = new();
        private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement>> completions = new();
        private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Task reader = Task.CompletedTask;
        public ConcurrentQueue<(string Target, JsonElement Payload)> Events { get; } = new();
        public static async Task<HubProbe> ConnectAsync(string address, string token) {
            var probe = new HubProbe();
            try {
                probe.socket.Options.SetRequestHeader("Authorization", "Bearer " + token);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await probe.socket.ConnectAsync(new UriBuilder(address) { Scheme = "ws", Path = "/hubs/notifications" }.Uri, timeout.Token);
                probe.reader = probe.ReadAsync();
                await probe.SendAsync(new { protocol = "json", version = 1 });
                await probe.ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
                return probe;
            } catch { await probe.DisposeAsync(); throw; }
        }
        private Task SendAsync(object message) => socket.SendAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(message) + '\u001e'), WebSocketMessageType.Text, true, stop.Token);
        public async Task<JsonElement> InvokeAsync(string method, Guid id) {
            var invocationId = Guid.NewGuid().ToString("N");
            var completion = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
            completions[invocationId] = completion;
            await SendAsync(new { type = 1, invocationId, target = method, arguments = new object[] { id } });
            return await completion.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }
        public async Task<JsonElement> EventAsync(string name) {
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < deadline) {
                foreach (var item in Events) if (item.Target == name) return item.Payload;
                await Task.Delay(25, stop.Token);
            }
            throw new TimeoutException($"No SignalR event {name} received.");
        }
        private async Task ReadAsync() {
            var buffer = new byte[65536]; var text = "";
            try {
                while (!stop.IsCancellationRequested) {
                    var result = await socket.ReceiveAsync(buffer.AsMemory(), stop.Token);
                    if (result.MessageType == WebSocketMessageType.Close) break;
                    text += Encoding.UTF8.GetString(buffer, 0, result.Count);
                    while (text.IndexOf('\u001e') is int end && end >= 0) {
                        var message = text[..end]; text = text[(end + 1)..];
                        using var json = JsonDocument.Parse(message); var root = json.RootElement;
                        if (!root.TryGetProperty("type", out _)) { ready.TrySetResult(); continue; }
                        if (root.TryGetProperty("target", out var target)) Events.Enqueue((target.GetString()!, root.GetProperty("arguments")[0].Clone()));
                        if (root.TryGetProperty("invocationId", out var id) && completions.TryRemove(id.GetString()!, out var completion)) completion.TrySetResult(root.Clone());
                    }
                }
            } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
              catch (WebSocketException) when (stop.IsCancellationRequested) { }
        }
        public async ValueTask DisposeAsync() {
            stop.Cancel(); socket.Abort();
            try { await reader; } finally { socket.Dispose(); stop.Dispose(); }
        }
    }
}
