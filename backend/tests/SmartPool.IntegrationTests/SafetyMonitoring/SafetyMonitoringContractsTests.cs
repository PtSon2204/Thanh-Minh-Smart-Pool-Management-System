using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SmartPool.Application.Features.SafetyMonitoring;
using SmartPool.Application.Interfaces.Services;
using SmartPool.Domain.Entities;
using SmartPool.Infrastructure.Persistence.DbContext;

namespace SmartPool.IntegrationTests.SafetyMonitoring;

public sealed partial class SafetyMonitoringTests
{
    [Fact(DisplayName = "CAM-IT-008-01 | CurrentHttpContracts_ExposeCameraStates_AndExcludeRemovedVideoFieldsAndRoutes"), Trait("PlanId", "LEG-01"), Trait("PlanId", "CAM-06")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "CAM-IT-008-01")]
    public async Task CurrentHttpContracts_ExposeCameraStates_AndExcludeRemovedVideoFieldsAndRoutes()
    {
        await using var app = await ApiAsync();
        try
        {
            using var client = new HttpClient
            {
                BaseAddress = new(app.Urls.Single())
            };
            client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "LIFEGUARD"));
            var analysis = await client.GetFromJsonAsync<CameraAnalysisDto>($"/api/cameras/{cameraId}/analysis");
            Assert.Equal("NotConfigured", analysis!.State);
            Assert.Empty(analysis.Risks);
            var frame = await client.GetAsync($"/api/cameras/{cameraId}/analysis/frame?frameId=missing");
            Assert.Equal(HttpStatusCode.Gone, frame.StatusCode);
            Assert.True(frame.Headers.CacheControl!.NoStore);
            var diagnosticResponse = await client.GetAsync($"/api/cameras/{cameraId}/diagnostics");
            Assert.Equal(HttpStatusCode.OK, diagnosticResponse.StatusCode);
            Assert.True(diagnosticResponse.Headers.CacheControl!.NoStore);
            Assert.Empty(JsonSerializer.Deserialize<JsonElement[]>(await diagnosticResponse.Content.ReadAsStringAsync())!);
            Guid id;
            await using (var db = new SmartPoolDbContext(options))
                id = (await Repo(db).RecordAsync(Event(), default)).Alert.Id;
            using var dto = JsonDocument.Parse(await client.GetStringAsync($"/api/alerts/{id}"));
            Assert.Equal(cameraId, dto.RootElement.GetProperty("cameraId").GetGuid());
            foreach (var legacy in new[]
            {
                "sourceType",
                "videoJobId",
                "videoTimestamp"
            }

            )
                Assert.False(dto.RootElement.TryGetProperty(legacy, out _));
            var actions = app.Services.GetRequiredService<IActionDescriptorCollectionProvider>().ActionDescriptors.Items.OfType<ControllerActionDescriptor>().ToArray();
            Assert.DoesNotContain(actions, x => x.ControllerName.Contains("Video", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(actions, x => (x.AttributeRouteInfo?.Template ?? "").Contains("video-analysis", StringComparison.OrdinalIgnoreCase));
            await using var verify = new SmartPoolDbContext(options);
            Assert.DoesNotContain(verify.Model.GetEntityTypes(), x => x.GetTableName() == "video_analysis_jobs");
            var properties = verify.Model.FindEntityType(typeof(Warning))!.GetProperties().Select(x => x.Name).ToArray();
            Assert.DoesNotContain("SourceType", properties);
            Assert.DoesNotContain("VideoJobId", properties);
            Assert.DoesNotContain("VideoTimestamp", properties);
            foreach (var sourcePath in new[]
            {
                "frontend/thanh-minh-smart-pool/src/routes/router.jsx",
                "frontend/thanh-minh-smart-pool/src/features/safety/services/monitoringService.js"
            }

            )
            {
                var source = await File.ReadAllTextAsync(Path.Combine(RepositoryRoot(), sourcePath));
                Assert.DoesNotContain("video-analysis", source, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("VideoAnalysisPage", source, StringComparison.Ordinal);
            }
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Theory, Trait("PlanId", "RISK-06")]
    [InlineData("MSA-AL-IT-024-01", "acknowledge", null)]
    [InlineData("MSA-AL-IT-024-02", "acknowledge", "")]
    [InlineData("MSA-AL-IT-024-03", "acknowledge", "INVALID")]
    [InlineData("MSA-AL-IT-024-04", "cancel", null)]
    [InlineData("MSA-AL-IT-024-05", "cancel", "")]
    [InlineData("MSA-AL-IT-024-06", "cancel", "INVALID")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-65")]
    [Trait("TestLevel", "Integration")]
    public async Task HandleAlert_InvalidExpectedSeverity_ReturnsBadRequestWithoutMutation(string testCaseId, string action, string? severity)
    {
        _ = testCaseId;
        await using var app = await ApiAsync();
        try
        {
            Guid id;
            await using (var db = new SmartPoolDbContext(options))
                id = (await Repo(db).RecordAsync(Event("CRITICAL"), default)).Alert.Id;
            using var client = new HttpClient
            {
                BaseAddress = new(app.Urls.Single())
            };
            client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "LIFEGUARD"));
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PatchAsJsonAsync($"/api/alerts/{id}/{action}", new { expectedSeverity = severity })).StatusCode);
            await using var verify = new SmartPoolDbContext(options);
            var warning = await verify.Warnings.AsNoTracking().SingleAsync();
            Assert.Equal("PENDING", warning.Status);
            Assert.Null(warning.VerifiedBy);
            Assert.Null(warning.VerifiedAt);
            Assert.Null(warning.IncidentId);
            Assert.Empty(await verify.Incidents.ToListAsync());
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Theory, Trait("PlanId", "RISK-06")]
    [InlineData("MSA-AL-IT-025-01", "acknowledge")]
    [InlineData("MSA-AL-IT-025-02", "cancel")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-65")]
    [Trait("TestLevel", "Integration")]
    public async Task HandleAlert_UnknownAlert_ReturnsNotFoundWithoutMutation(string testCaseId, string action)
    {
        _ = testCaseId;
        await using var app = await ApiAsync();
        try
        {
            Guid id;
            await using (var db = new SmartPoolDbContext(options))
                id = (await Repo(db).RecordAsync(Event("CRITICAL"), default)).Alert.Id;
            using var client = new HttpClient
            {
                BaseAddress = new(app.Urls.Single())
            };
            client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "LIFEGUARD"));
            Assert.Equal(HttpStatusCode.NotFound, (await client.PatchAsJsonAsync($"/api/alerts/{Guid.NewGuid()}/{action}", new { expectedSeverity = "CRITICAL" })).StatusCode);
            await using var verify = new SmartPoolDbContext(options);
            var warning = await verify.Warnings.AsNoTracking().SingleAsync();
            Assert.Equal("PENDING", warning.Status);
            Assert.Null(warning.VerifiedBy);
            Assert.Null(warning.VerifiedAt);
            Assert.Null(warning.IncidentId);
            Assert.Empty(await verify.Incidents.ToListAsync());
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact(DisplayName = "MSA-HI-IT-011-01 | ManualClientRequestId_IsCorrelationOnly_AndTwoHttpRequestsCreateTwoIncidents"), Trait("PlanId", "MAN-02")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-66")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "MSA-HI-IT-011-01")]
    public async Task ManualClientRequestId_IsCorrelationOnly_AndTwoHttpRequestsCreateTwoIncidents()
    {
        await using var app = await ApiAsync();
        try
        {
            using var client = new HttpClient
            {
                BaseAddress = new(app.Urls.Single())
            };
            client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "LIFEGUARD"));
            var correlation = Guid.NewGuid();
            var ids = new List<Guid>();
            foreach (var _ in Enumerable.Range(0, 2))
            {
                var response = await client.PostAsJsonAsync("/api/safety-alerts/activate", new { zone = "  Manual Pool  ", level = "EMERGENCY", clientRequestId = correlation });
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                Assert.Equal(correlation, payload.RootElement.GetProperty("clientRequestId").GetGuid());
                ids.Add(payload.RootElement.GetProperty("alertId").GetGuid());
            }

            Assert.Equal(2, ids.Distinct().Count());
            await using var verify = new SmartPoolDbContext(options);
            var incidents = await verify.Incidents.AsNoTracking().Where(x => ids.Contains(x.Id)).ToArrayAsync();
            Assert.Equal(2, incidents.Length);
            Assert.All(incidents, x =>
            {
                Assert.Equal("Manual Pool", x.Location);
                Assert.Equal("Pending", x.Status);
                Assert.Null(x.WarningId);
                Assert.Null(x.CameraId);
                Assert.Equal(apiUserIds["LIFEGUARD"], x.ReportedBy);
            });
            Assert.Empty(await verify.Warnings.ToListAsync());
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact(DisplayName = "MSA-HI-IT-012-01 | ManualPublishFailure_LeavesCommittedIncident_WhenHttpRequestFails"), Trait("PlanId", "MAN-02")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-66")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "MSA-HI-IT-012-01")]
    public async Task ManualPublishFailure_LeavesCommittedIncident_WhenHttpRequestFails()
    {
        await using var app = await ApiAsync(configureTestServices: services =>
        {
            services.RemoveAll<INotificationService>();
            services.AddSingleton<INotificationService, FailingNotifications>();
        });
        try
        {
            using var client = new HttpClient
            {
                BaseAddress = new(app.Urls.Single())
            };
            client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "LIFEGUARD"));
            var response = await client.PostAsJsonAsync("/api/safety-alerts/activate", new { zone = "Notification Outage", level = "EMERGENCY" });
            Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
            await using var verify = new SmartPoolDbContext(options);
            var incident = await verify.Incidents.AsNoTracking().SingleAsync();
            Assert.Equal("Notification Outage", incident.Location);
            Assert.Equal("Pending", incident.Status);
            Assert.Empty(await verify.Warnings.ToListAsync());
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Theory, Trait("PlanId", "CFG-01")]
    [InlineData("CFG-IT-008-01", "confidenceThreshold", -0.01)]
    [InlineData("CFG-IT-008-02", "confidenceThreshold", 1.01)]
    [InlineData("CFG-IT-008-03", "warningRatio", .7)]
    [InlineData("CFG-IT-008-04", "recoveryRatio", .4)]
    [InlineData("CFG-IT-008-05", "criticalRatio", 1.01)]
    [InlineData("CFG-IT-008-06", "windowSeconds", 0)]
    [InlineData("CFG-IT-008-07", "maxObservationGapSeconds", 0)]
    [InlineData("CFG-IT-008-08", "criticalHoldSeconds", 0)]
    [InlineData("CFG-IT-008-09", "recoveryHoldSeconds", 0)]
    [InlineData("CFG-IT-008-10", "cooldownSeconds", -1)]
    [InlineData("CFG-IT-008-11", "minObservations", 1)]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-68")]
    [Trait("TestLevel", "Integration")]
    public async Task InvalidThresholdBoundary_Returns400_WithoutChangingVersionOrEffectiveOptions(string testCaseId, string field, double value)
    {
        _ = testCaseId;
        await using var app = await ApiAsync();
        try
        {
            using var client = new HttpClient
            {
                BaseAddress = new(app.Urls.Single())
            };
            client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "ADMIN"));
            const string path = "/api/thresholds/safety-monitoring";
            var before = await client.GetFromJsonAsync<SafetyThresholdsDto>(path);
            // Explicit dictionary uses the server's camelCase field names.
            var payload = new Dictionary<string, object>
            {
                ["confidenceThreshold"] = .6,
                ["warningRatio"] = .4,
                ["criticalRatio"] = .7,
                ["recoveryRatio"] = .2,
                ["criticalHoldSeconds"] = 3,
                ["recoveryHoldSeconds"] = 5,
                ["cooldownSeconds"] = 15,
                ["windowSeconds"] = 5,
                ["maxObservationGapSeconds"] = 3,
                ["minObservations"] = 3
            };
            payload[field] = field == "minObservations" ? (object)(int)value : value;
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(path, payload)).StatusCode);
            var after = await client.GetFromJsonAsync<SafetyThresholdsDto>(path);
            Assert.Equal(before, after);
            Assert.Equal(before!.ConfidenceThreshold, app.Services.GetRequiredService<IRiskThresholds>().Current.ConfidenceThreshold);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact(DisplayName = "MSA-HI-IT-013-01 | IncidentReport_ReflectsManualAndAcknowledgedAiRows_ButNotCancelledWarning"), Trait("PlanId", "HIS-03")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-67")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "MSA-HI-IT-013-01")]
    public async Task IncidentReport_ReflectsManualAndAcknowledgedAiRows_ButNotCancelledWarning()
    {
        await using var app = await ApiAsync();
        try
        {
            using var client = new HttpClient
            {
                BaseAddress = new(app.Urls.Single())
            };
            const string path = "/api/v1/reports/incidents";
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(path)).StatusCode);
            client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "CUSTOMER"));
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(path)).StatusCode);
            client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "ADMIN"));
            await using (var permissions = new SmartPoolDbContext(options))
                await permissions.Roles.Where(x => x.Name == "ADMIN").ExecuteUpdateAsync(set => set.SetProperty(x => x.Permissions, "{\"reports\":[\"read\"]}"));
            using var before = JsonDocument.Parse(await client.GetStringAsync(path));
            var initial = before.RootElement.GetProperty("totalIncidents").GetInt32();
            Guid critical;
            Guid warning;
            await using (var db = new SmartPoolDbContext(options))
            {
                critical = (await Repo(db).RecordAsync(Event("CRITICAL", episode: "report-critical"), default)).Alert.Id;
                warning = (await Repo(db).RecordAsync(Event(episode: "report-warning"), default)).Alert.Id;
            }

            Assert.Equal(HttpStatusCode.OK, (await client.PatchAsJsonAsync($"/api/alerts/{critical}/acknowledge", new { expectedSeverity = "CRITICAL" })).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.PatchAsJsonAsync($"/api/alerts/{warning}/cancel", new { expectedSeverity = "WARNING" })).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/safety-alerts/activate", new { zone = "Report Pool", level = "EMERGENCY" })).StatusCode);
            using var after = JsonDocument.Parse(await client.GetStringAsync(path));
            Assert.Equal(initial + 2, after.RootElement.GetProperty("totalIncidents").GetInt32());
            await using var verify = new SmartPoolDbContext(options);
            Assert.Equal(2, await verify.Incidents.CountAsync());
            Assert.False(await verify.Incidents.AnyAsync(x => x.WarningId == warning));
        }
        finally
        {
            await app.StopAsync();
        }
    }
}
