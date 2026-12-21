using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using SmartPool.API.Authorization;
using SmartPool.Application.Features.SafetyMonitoring;
using Microsoft.EntityFrameworkCore;
using SmartPool.Infrastructure.Persistence.DbContext;

namespace SmartPool.IntegrationTests.SafetyMonitoring;

public sealed partial class SafetyMonitoringTests
{
    [Fact(DisplayName = "MSA-AL-IT-023-01 | HttpWarningAcknowledgement_RacingControlledEscalation_NeverAcknowledgesUnreviewedCritical"), Trait("PlanId", "RISK-08")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-65")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "MSA-AL-IT-023-01")]
    public async Task HttpWarningAcknowledgement_RacingControlledEscalation_NeverAcknowledgesUnreviewedCritical()
    {
        Guid original;
        await using (var seed = new SmartPoolDbContext(options))
            original = (await Repo(seed).RecordAsync(Event(), default)).Alert.Id;
        await using var app = await ApiAsync(configureTestRoutes: application =>
        {
            application.MapPost("/test/safety/escalate", async (ISafetyMonitoringService service) => await service.RecordAsync(Event("CRITICAL"), default)).RequireAuthorization(AuthorizationPolicies.SafetyOperators);
        });
        try
        {
            using var a = new HttpClient
            {
                BaseAddress = new(app.Urls.Single())
            };
            using var b = new HttpClient
            {
                BaseAddress = a.BaseAddress
            };
            a.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "LIFEGUARD"));
            b.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "ADMIN"));
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            async Task<HttpResponseMessage> Acknowledge()
            {
                await gate.Task;
                return await a.PatchAsJsonAsync($"/api/alerts/{original}/acknowledge", new { expectedSeverity = "WARNING" });
            }

            async Task<HttpResponseMessage> Escalate()
            {
                await gate.Task;
                return await b.PostAsync("/test/safety/escalate", null);
            }

            var ackTask = Acknowledge();
            var escalateTask = Escalate();
            gate.SetResult();
            using var acknowledged = await ackTask;
            using var escalated = await escalateTask;
            Assert.Contains(acknowledged.StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.Conflict });
            Assert.Equal(HttpStatusCode.OK, escalated.StatusCode);
            var body = await escalated.Content.ReadFromJsonAsync<RiskWriteResult>();
            await using var verify = new SmartPoolDbContext(options);
            var critical = await verify.Warnings.AsNoTracking().SingleAsync(x => x.Id == body!.Alert.Id);
            Assert.Equal("CRITICAL", critical.SeverityLevel);
            Assert.Equal("PENDING", critical.Status);
            Assert.Empty(await verify.Incidents.ToListAsync());
            if (critical.Id != original)
                Assert.Equal("ACKNOWLEDGED", (await verify.Warnings.AsNoTracking().SingleAsync(x => x.Id == original)).Status);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Theory, Trait("PlanId", "RISK-08")]
    [InlineData("MSA-HI-IT-010-01", "acknowledge", "acknowledge")]
    [InlineData("MSA-HI-IT-010-02", "acknowledge", "cancel")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Integration")]
    public async Task ConcurrentHttpActions_CommitOneTerminalState_AndAtMostOneIncident(string testCaseId, string first, string second)
    {
        _ = testCaseId;
        await using var app = await ApiAsync();
        try
        {
            Guid id;
            await using (var db = new SmartPoolDbContext(options))
                id = (await Repo(db).RecordAsync(Event("CRITICAL"), default)).Alert.Id;
            using var a = new HttpClient
            {
                BaseAddress = new(app.Urls.Single())
            };
            using var b = new HttpClient
            {
                BaseAddress = a.BaseAddress
            };
            a.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "ADMIN"));
            b.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "LIFEGUARD"));
            var barrier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            async Task<HttpResponseMessage> Act(HttpClient client, string action)
            {
                await barrier.Task;
                return await client.PatchAsJsonAsync($"/api/alerts/{id}/{action}", new { expectedSeverity = "CRITICAL" });
            }

            var one = Act(a, first);
            var two = Act(b, second);
            barrier.SetResult();
            var results = await Task.WhenAll(one, two);
            Assert.Single(results, x => x.StatusCode == HttpStatusCode.OK);
            Assert.Single(results, x => x.StatusCode == HttpStatusCode.Conflict);
            await using var verify = new SmartPoolDbContext(options);
            var warning = await verify.Warnings.AsNoTracking().SingleAsync(x => x.Id == id);
            Assert.Contains(warning.Status, new[] { "ACKNOWLEDGED", "CANCELLED" });
            var incidents = await verify.Incidents.AsNoTracking().Where(x => x.WarningId == id).ToListAsync();
            Assert.Equal(warning.Status == "ACKNOWLEDGED" ? 1 : 0, incidents.Count);
            if (incidents.Count == 1)
            {
                Assert.Equal(incidents[0].Id, warning.IncidentId);
                Assert.Equal(cameraId, incidents[0].CameraId);
                Assert.Equal(warning.ImageUrl, incidents[0].ImageIncidents);
            }

            Assert.NotNull(warning.VerifiedBy);
            Assert.NotNull(warning.VerifiedAt);
            foreach (var response in results)
                response.Dispose();
        }
        finally
        {
            await app.StopAsync();
        }
    }
}
