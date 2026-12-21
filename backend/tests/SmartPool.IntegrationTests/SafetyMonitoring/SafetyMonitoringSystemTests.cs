using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SmartPool.Application.Features.ManageSafetyAlerts.Queries.GetSafetyIncidents;
using SmartPool.Application.Features.SafetyMonitoring;
using SmartPool.Infrastructure.Persistence.DbContext;

namespace SmartPool.IntegrationTests.SafetyMonitoring;

public sealed partial class SafetyMonitoringTests
{
    [Fact(DisplayName = "MSA-HI-ST-001-01 | SafetySystem_EngineEscalation_RequiresReviewedHttpAcknowledgement_AndPublishesCommittedIncident")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-65")]
    [Trait("TestLevel", "System")]
    [Trait("TestCaseId", "MSA-HI-ST-001-01")]
    public async Task SafetySystem_EngineEscalation_RequiresReviewedHttpAcknowledgement_AndPublishesCommittedIncident()
    {
        await using var app = await ApiAsync();
        try
        {
            var token = await TokenAsync(app, "LIFEGUARD");
            await using var hub = await HubProbe.ConnectAsync(app.Urls.Single(), token);
            // Invocation completion is a barrier for operator group membership.
            await hub.InvokeAsync("UnsubscribeCameraAnalysis", cameraId);
            using var http = new HttpClient
            {
                BaseAddress = new(app.Urls.Single())
            };
            http.DefaultRequestHeaders.Authorization = new("Bearer", token);
            var engine = new RiskDecisionEngine(new RiskOptions());
            var observedAt = DateTime.UtcNow.AddSeconds(-5);
            async Task Feed(int time)
            {
                using var scope = app.Services.CreateScope();
                var service = scope.ServiceProvider.GetRequiredService<ISafetyMonitoringService>();
                foreach (var decision in engine.Observe(time, [new("system-track", "drowning", .9, [.1, .1, .3, .5])]))
                    await service.RecordAsync(new(cameraId, decision, .9, observedAt.AddSeconds(time), "https://example.test/system-snapshot.jpg"), default);
            }

            await Feed(0);
            await Feed(1);
            await using (var early = new SmartPoolDbContext(options))
                Assert.Empty(await early.Warnings.ToListAsync());
            await Feed(2);
            var created = await hub.EventAsync("alert_created");
            var id = created.GetProperty("id").GetGuid();
            Assert.Equal("WARNING", created.GetProperty("severity").GetString());
            await Feed(3);
            await Feed(4);
            await Feed(5);
            var escalated = await hub.EventAsync("alert_escalated");
            Assert.Equal(id, escalated.GetProperty("id").GetGuid());
            Assert.Equal("CRITICAL", escalated.GetProperty("severity").GetString());
            using var stale = await http.PatchAsJsonAsync($"/api/alerts/{id}/acknowledge", new { expectedSeverity = "WARNING" });
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
            var pending = await http.GetFromJsonAsync<AlertDto>($"/api/alerts/{id}");
            Assert.Equal("PENDING", pending!.Status);
            Assert.Null(pending.IncidentId);
            using var accepted = await http.PatchAsJsonAsync($"/api/alerts/{id}/acknowledge", new { expectedSeverity = "CRITICAL" });
            Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
            var acknowledged = await accepted.Content.ReadFromJsonAsync<AlertDto>();
            Assert.Equal("ACKNOWLEDGED", acknowledged!.Status);
            Assert.NotNull(acknowledged.IncidentId);
            Assert.Equal(acknowledged.IncidentId, (await hub.EventAsync("incident_created")).GetProperty("incidentId").GetGuid());
            Assert.Equal("ACKNOWLEDGED", (await hub.EventAsync("alert_updated")).GetProperty("status").GetString());
            // An event has reached an actual socket; its linked data must already be readable.
            var history = await http.GetFromJsonAsync<GetSafetyIncidentsResult>("/api/safety-alerts/incidents?sourceType=camera");
            Assert.Equal(1, history!.TotalCount);
            using var duplicate = await http.PatchAsJsonAsync($"/api/alerts/{id}/acknowledge", new { expectedSeverity = "CRITICAL" });
            Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
            await Feed(6);
            await using var verify = new SmartPoolDbContext(options);
            var warning = await verify.Warnings.AsNoTracking().SingleAsync();
            var incident = await verify.Incidents.AsNoTracking().SingleAsync();
            Assert.Equal(id, warning.Id);
            Assert.Equal(incident.Id, warning.IncidentId);
            Assert.Equal(id, incident.WarningId);
            Assert.Equal(warning.ImageUrl, incident.ImageIncidents);
            Assert.Equal(apiUserIds["LIFEGUARD"], incident.ReportedBy);
        }
        finally
        {
            await app.StopAsync();
        }
    }
}
