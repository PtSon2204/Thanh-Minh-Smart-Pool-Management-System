using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SmartPool.Application.Features.ManageSafetyAlerts.Queries.GetSafetyIncidents;
using SmartPool.Application.Features.SafetyMonitoring;
using SmartPool.Infrastructure.Persistence.DbContext;

namespace SmartPool.IntegrationTests.SafetyMonitoring;

public sealed partial class SafetyMonitoringTests
{
    [Fact(DisplayName = "SC66-ST-001 | Lifeguard_ActivatesRescue_OperatorReceivesNotification_AndIncidentRemainsReadable")]
    [Trait("SafetyScope", "true"), Trait("TestLevel", "System"), Trait("TestCaseId", "SC66-ST-001"), Trait("UseCase", "SC-66")]
    public async Task Lifeguard_ActivatesRescue_OperatorReceivesNotification_AndIncidentRemainsReadable()
    {
        await using var app = await ApiAsync();
        try
        {
            var token = await TokenAsync(app, "LIFEGUARD");
            await using var recipient = await HubProbe.ConnectAsync(app.Urls.Single(), token);
            await recipient.InvokeAsync("UnsubscribeCameraAnalysis", cameraId);
            using var client = new HttpClient { BaseAddress = new(app.Urls.Single()) };
            client.DefaultRequestHeaders.Authorization = new("Bearer", token);
            var correlation = Guid.NewGuid();
            using var response = await client.PostAsJsonAsync("/api/safety-alerts/activate", new
            { zone = "Training Pool East", level = "EMERGENCY", description = "Swimmer needs immediate assistance", clientRequestId = correlation });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var id = payload.RootElement.GetProperty("alertId").GetGuid();
            var delivered = await recipient.EventAsync("safety_alert");
            Assert.Equal(id, delivered.GetProperty("alertId").GetGuid());
            Assert.Equal("Training Pool East", delivered.GetProperty("zone").GetString());
            Assert.Equal(correlation, delivered.GetProperty("clientRequestId").GetGuid());
            var detail = await client.GetFromJsonAsync<SafetyIncidentDto>($"/api/safety-alerts/incidents/{id}");
            Assert.NotNull(detail);
            Assert.Equal(id, detail.Id);
            Assert.Equal("Pending", detail.Status);
            Assert.Equal("Training Pool East", detail.Zone);
            client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "CUSTOMER"));
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/safety-alerts/activate",
                new { zone = "Unauthorized Pool", level = "EMERGENCY" })).StatusCode);
            await using var verify = new SmartPoolDbContext(options);
            Assert.Equal(1, await verify.Incidents.CountAsync());
            Assert.Empty(await verify.Warnings.ToListAsync());
        }
        finally { await app.StopAsync(); }
    }

    [Fact(DisplayName = "SC67-ST-001 | Operator_SearchesCombinedHistoryFilters_PaginatesAndInspectsMatchingIncident")]
    [Trait("SafetyScope", "true"), Trait("TestLevel", "System"), Trait("TestCaseId", "SC67-ST-001"), Trait("UseCase", "SC-67")]
    public async Task Operator_SearchesCombinedHistoryFilters_PaginatesAndInspectsMatchingIncident()
    {
        await using var app = await ApiAsync();
        try
        {
            using var client = new HttpClient { BaseAddress = new(app.Urls.Single()) };
            client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "LIFEGUARD"));
            foreach (var zone in new[] { "History East", "History East", "History West" })
                Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/safety-alerts/activate",
                    new { zone, level = "EMERGENCY", description = "History drill" })).StatusCode);
            const string filtered = "/api/safety-alerts/incidents?search=History%20East&sourceType=lifeguard&status=Pending&pageSize=1";
            var first = await client.GetFromJsonAsync<GetSafetyIncidentsResult>(filtered+"&pageNumber=1");
            var second = await client.GetFromJsonAsync<GetSafetyIncidentsResult>(filtered+"&pageNumber=2");
            Assert.Equal(2, first!.TotalCount);
            Assert.Equal(2, second!.TotalCount);
            var row = Assert.Single(first.Items);
            Assert.NotEqual(row.Id, Assert.Single(second.Items).Id);
            var detail = await client.GetFromJsonAsync<SafetyIncidentDto>($"/api/safety-alerts/incidents/{row.Id}");
            Assert.Equal(row.Id, detail!.Id);
            Assert.Equal("History East", detail.Zone);
            Assert.Equal("History drill", detail.Description);
            Assert.Equal("Pending", detail.Status);
            var empty = await client.GetFromJsonAsync<GetSafetyIncidentsResult>("/api/safety-alerts/incidents?search=does-not-exist");
            Assert.Equal(0, empty!.TotalCount);
            Assert.Empty(empty.Items);
            client.DefaultRequestHeaders.Authorization = null;
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(filtered)).StatusCode);
        }
        finally { await app.StopAsync(); }
    }

    [Fact(DisplayName = "SC68-ST-001 | Admin_SavesThresholds_InvalidUpdatePreservesSettings_AndNewHostReloadsApprovedVersion")]
    [Trait("SafetyScope", "true"), Trait("TestLevel", "System"), Trait("TestCaseId", "SC68-ST-001"), Trait("UseCase", "SC-68")]
    public async Task Admin_SavesThresholds_InvalidUpdatePreservesSettings_AndNewHostReloadsApprovedVersion()
    {
        SafetyThresholdsDto saved;
        const string path = "/api/thresholds/safety-monitoring";
        await using (var app = await ApiAsync(configureTestServices: AddObservationBoundary, configureTestRoutes: MapObservationBoundary))
        {
            try
            {
                using var client = new HttpClient { BaseAddress = new(app.Urls.Single()) };
                client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "ADMIN"));
                var initial = (await client.GetFromJsonAsync<SafetyThresholdsDto>(path))!;
                Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(path, initial with { ConfidenceThreshold = .9 })).StatusCode);
                // The .85 detection is below .9 before the change and above .83
                // afterward. No model weights, ratios or hold times are altered.
                for (var second = 0; second < 3; second++)
                {
                    using var observation = await client.PostAsJsonAsync("/test/safety/observations", new { seconds = second, confidence = .85 });
                    Assert.Equal(HttpStatusCode.OK, observation.StatusCode);
                    using var observed = JsonDocument.Parse(await observation.Content.ReadAsStringAsync());
                    Assert.Equal(0, observed.RootElement.GetProperty("decisions").GetInt32());
                }
                await using (var empty = new SmartPoolDbContext(options)) Assert.Empty(await empty.Warnings.ToListAsync());
                var before = await client.GetFromJsonAsync<SafetyThresholdsDto>(path);
                var requested = before! with { ConfidenceThreshold = .83 };
                using var response = await client.PutAsJsonAsync(path, requested);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                saved = (await response.Content.ReadFromJsonAsync<SafetyThresholdsDto>())!;
                Assert.Equal(.83, saved.ConfidenceThreshold);
                Assert.True(saved.Version > before.Version);
                await using var hub = await HubProbe.ConnectAsync(app.Urls.Single(), await TokenAsync(app, "LIFEGUARD"));
                for (var second = 3; second < 6; second++)
                    Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/test/safety/observations", new { seconds = second, confidence = .85 })).StatusCode);
                var created = await hub.EventAsync("alert_created");
                Assert.Equal("WARNING", created.GetProperty("severity").GetString());
                await using (var changed = new SmartPoolDbContext(options))
                {
                    var alert = Assert.Single(await changed.Warnings.AsNoTracking().ToListAsync());
                    Assert.Equal(created.GetProperty("id").GetGuid(), alert.Id);
                    Assert.Equal(cameraId, alert.CamId);
                    Assert.Equal("WARNING", alert.SeverityLevel);
                    Assert.Empty(await changed.Incidents.ToListAsync());
                }
                var persisted = (await client.GetFromJsonAsync<SafetyThresholdsDto>(path))!;
                // PostgreSQL timestamps have microsecond precision, while the
                // immediate .NET acknowledgement can still carry 100 ns ticks.
                // Compare every field at storage precision, then use the exact
                // persisted DTO as the baseline for rejected-update assertions.
                Assert.Equal(AtPostgresPrecision(saved), persisted);
                saved = persisted;
                Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(path, requested with { ConfidenceThreshold = 1.01 })).StatusCode);
                Assert.Equal(saved, await client.GetFromJsonAsync<SafetyThresholdsDto>(path));
                client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "LIFEGUARD"));
                Assert.Equal(saved, await client.GetFromJsonAsync<SafetyThresholdsDto>(path));
                Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync(path, requested)).StatusCode);
            }
            finally { await app.StopAsync(); }
        }
        await using var restarted = await ApiAsync();
        try
        {
            using var client = new HttpClient { BaseAddress = new(restarted.Urls.Single()) };
            client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(restarted, "ADMIN"));
            var reloaded = await client.GetFromJsonAsync<SafetyThresholdsDto>(path);
            Assert.Equal(saved.ConfidenceThreshold, reloaded!.ConfidenceThreshold);
            Assert.Equal(saved.Version, reloaded.Version);
            Assert.Equal("DATABASE", reloaded.Origin);
        }
        finally { await restarted.StopAsync(); }
    }

    private static SafetyThresholdsDto AtPostgresPrecision(SafetyThresholdsDto value) => value with
    {
        UpdatedAt = value.UpdatedAt is { } timestamp
            ? new DateTime(timestamp.Ticks / 10 * 10, timestamp.Kind) : null
    };
}
