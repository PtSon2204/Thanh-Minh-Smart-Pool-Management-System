using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using SmartPool.Domain.Entities;
using SmartPool.Infrastructure.Persistence.DbContext;

namespace SmartPool.IntegrationTests.SafetyMonitoring;

public sealed partial class SafetyMonitoringTests
{
    [Fact(DisplayName = "MSA-AL-IT-002-01 | CancelAlert_MissingSeverity_ReturnsBadRequest")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-65")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "MSA-AL-IT-002-01")]
    public async Task CancelAlert_MissingSeverity_ReturnsBadRequest()
    {
        await using var app = await ApiAsync();
        try
        {
            using var client = new HttpClient
            {
                BaseAddress = new(app.Urls.Single())
            };
            client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "ADMIN"));
            Guid id;
            await using (var db = new SmartPoolDbContext(options))
            {
                var repo = Repo(db);
                id = (await repo.RecordAsync(Event("WARNING"), default)).Alert.Id;
                Assert.Equal(id, (await repo.RecordAsync(Event("CRITICAL"), default)).Alert.Id);
            }

            var response = await client.PatchAsync($"/api/alerts/{id}/cancel", null);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            await using var verify = new SmartPoolDbContext(options);
            var warning = await verify.Warnings.AsNoTracking().SingleAsync(x => x.Id == id);
            Assert.Equal("PENDING", warning.Status);
            Assert.Equal("CRITICAL", warning.SeverityLevel);
            Assert.Null(warning.IncidentId);
            Assert.Empty(await verify.Incidents.ToListAsync());
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact(DisplayName = "MSA-AL-IT-003-01 | CancelAlert_StaleWarningSeverity_ReturnsConflict")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-65")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "MSA-AL-IT-003-01")]
    public async Task CancelAlert_StaleWarningSeverity_ReturnsConflict()
    {
        await using var app = await ApiAsync();
        try
        {
            using var client = new HttpClient
            {
                BaseAddress = new(app.Urls.Single())
            };
            client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "ADMIN"));
            Guid id;
            await using (var db = new SmartPoolDbContext(options))
            {
                var repo = Repo(db);
                id = (await repo.RecordAsync(Event("WARNING"), default)).Alert.Id;
                Assert.Equal(id, (await repo.RecordAsync(Event("CRITICAL"), default)).Alert.Id);
            }

            var response = await client.PatchAsJsonAsync($"/api/alerts/{id}/cancel", new { expectedSeverity = "WARNING" });
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            await using var verify = new SmartPoolDbContext(options);
            var warning = await verify.Warnings.AsNoTracking().SingleAsync(x => x.Id == id);
            Assert.Equal("PENDING", warning.Status);
            Assert.Equal("CRITICAL", warning.SeverityLevel);
            Assert.Null(warning.IncidentId);
            Assert.Empty(await verify.Incidents.ToListAsync());
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact(DisplayName = "MSA-AL-IT-004-01 | CancelAlert_ReviewedCriticalSeverity_ReturnsOK")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-65")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "MSA-AL-IT-004-01")]
    public async Task CancelAlert_ReviewedCriticalSeverity_ReturnsOK()
    {
        await using var app = await ApiAsync();
        try
        {
            using var client = new HttpClient
            {
                BaseAddress = new(app.Urls.Single())
            };
            client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "ADMIN"));
            Guid id;
            await using (var db = new SmartPoolDbContext(options))
            {
                var repo = Repo(db);
                id = (await repo.RecordAsync(Event("WARNING"), default)).Alert.Id;
                Assert.Equal(id, (await repo.RecordAsync(Event("CRITICAL"), default)).Alert.Id);
            }

            var response = await client.PatchAsJsonAsync($"/api/alerts/{id}/cancel", new { expectedSeverity = "CRITICAL" });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            await using var verify = new SmartPoolDbContext(options);
            var warning = await verify.Warnings.AsNoTracking().SingleAsync(x => x.Id == id);
            Assert.Equal("CANCELLED", warning.Status);
            Assert.Equal("CRITICAL", warning.SeverityLevel);
            Assert.Empty(await verify.Incidents.ToListAsync());
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Theory]
    [InlineData("MSA-HI-IT-001-01", "ADMIN")]
    [InlineData("MSA-HI-IT-001-02", "LIFEGUARD")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-67")]
    [Trait("TestLevel", "Integration")]
    public async Task AcknowledgeCritical_AllowedRole_PersistsLinkedIncidentHistory(string testCaseId, string role)
    {
        _ = testCaseId;
        await using var app = await ApiAsync();
        using var client = new HttpClient
        {
            BaseAddress = new(app.Urls.Single())
        };
        client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, role));
        Guid alertId;
        await using (var db = new SmartPoolDbContext(options))
            alertId = (await Repo(db).RecordAsync(Event("CRITICAL"), default)).Alert.Id;
        var response = await client.PatchAsJsonAsync($"/api/alerts/{alertId}/acknowledge", new { expectedSeverity = "CRITICAL" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var handled = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("ACKNOWLEDGED", handled.RootElement.GetProperty("status").GetString());
        var incidentId = handled.RootElement.GetProperty("incidentId").GetGuid();
        using var history = JsonDocument.Parse(await client.GetStringAsync("/api/safety-alerts/incidents?sourceType=camera"));
        var incident = Assert.Single(history.RootElement.GetProperty("items").EnumerateArray(), item => item.GetProperty("id").GetGuid() == incidentId);
        Assert.Equal("Area A", incident.GetProperty("zone").GetString());
        Assert.Equal("EMERGENCY", incident.GetProperty("severityLevel").GetString());
        Assert.Equal("Pending", incident.GetProperty("status").GetString());
        Assert.Equal("Camera AI giám sát", incident.GetProperty("sourceType").GetString());
        await using var verify = new SmartPoolDbContext(options);
        Assert.Equal(1, await verify.Incidents.CountAsync(row => row.WarningId == alertId && row.CameraId == cameraId));
        Assert.Equal(incidentId, (await verify.Warnings.AsNoTracking().SingleAsync(row => row.Id == alertId)).IncidentId);
        await app.StopAsync();
    }

    [Theory]
    [InlineData("MSA-AL-IT-005-01", "ADMIN")]
    [InlineData("MSA-AL-IT-005-02", "LIFEGUARD")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-65")]
    [Trait("TestLevel", "Integration")]
    public async Task AcknowledgeCritical_AlreadyAcknowledged_ReturnsConflictWithoutDuplicate(string testCaseId, string role)
    {
        _ = testCaseId;
        await using var app = await ApiAsync();
        using var client = new HttpClient
        {
            BaseAddress = new(app.Urls.Single())
        };
        client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, role));
        Guid alertId;
        await using (var db = new SmartPoolDbContext(options))
            alertId = (await Repo(db).RecordAsync(Event("CRITICAL"), default)).Alert.Id;
        Assert.Equal(HttpStatusCode.OK, (await client.PatchAsJsonAsync($"/api/alerts/{alertId}/acknowledge", new { expectedSeverity = "CRITICAL" })).StatusCode);
        var duplicate = await client.PatchAsJsonAsync($"/api/alerts/{alertId}/acknowledge", new { expectedSeverity = "CRITICAL" });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        await using var verify = new SmartPoolDbContext(options);
        Assert.Equal(1, await verify.Incidents.CountAsync(row => row.WarningId == alertId && row.CameraId == cameraId));
        var incident = await verify.Incidents.SingleAsync(row => row.WarningId == alertId);
        Assert.Equal(incident.Id, (await verify.Warnings.AsNoTracking().SingleAsync(row => row.Id == alertId)).IncidentId);
        await app.StopAsync();
    }

    [Theory]
    [InlineData("MSA-HI-IT-002-01", "WARNING", "acknowledge")]
    [InlineData("MSA-HI-IT-002-02", "CRITICAL", "cancel")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-67")]
    [Trait("TestLevel", "Integration")]
    public async Task NonIncidentAlertActions_DoNotAddRowsToIncidentHistory(string testCaseId, string severity, string action)
    {
        _ = testCaseId;
        await using var app = await ApiAsync();
        using var client = new HttpClient
        {
            BaseAddress = new(app.Urls.Single())
        };
        client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "ADMIN"));
        Guid alertId;
        await using (var db = new SmartPoolDbContext(options))
            alertId = (await Repo(db).RecordAsync(Event(severity), default)).Alert.Id;
        Assert.Equal(HttpStatusCode.OK, (await client.PatchAsJsonAsync($"/api/alerts/{alertId}/{action}", new { expectedSeverity = severity })).StatusCode);
        using var history = JsonDocument.Parse(await client.GetStringAsync("/api/safety-alerts/incidents"));
        Assert.Empty(history.RootElement.GetProperty("items").EnumerateArray());
        await using var verify = new SmartPoolDbContext(options);
        Assert.False(await verify.Incidents.AnyAsync(row => row.WarningId == alertId));
        await app.StopAsync();
    }

    [Fact(DisplayName = "MSA-AL-IT-006-01 | AcknowledgeAlert_MissingSeverity_ReturnsBadRequest")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-65")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "MSA-AL-IT-006-01")]
    public async Task AcknowledgeAlert_MissingSeverity_ReturnsBadRequest()
    {
        await using var app = await ApiAsync();
        try
        {
            using var client = new HttpClient
            {
                BaseAddress = new(app.Urls.Single())
            };
            client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "ADMIN"));
            Guid id;
            await using (var db = new SmartPoolDbContext(options))
            {
                var repo = Repo(db);
                id = (await repo.RecordAsync(Event("WARNING"), default)).Alert.Id;
                Assert.Equal(id, (await repo.RecordAsync(Event("CRITICAL"), default)).Alert.Id);
            }

            var response = await client.PatchAsync($"/api/alerts/{id}/acknowledge", null);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            await using var verify = new SmartPoolDbContext(options);
            var warning = await verify.Warnings.AsNoTracking().SingleAsync(x => x.Id == id);
            Assert.Equal("PENDING", warning.Status);
            Assert.Equal("CRITICAL", warning.SeverityLevel);
            Assert.Null(warning.IncidentId);
            Assert.Empty(await verify.Incidents.ToListAsync());
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact(DisplayName = "MSA-AL-IT-007-01 | AcknowledgeAlert_StaleWarningSeverity_ReturnsConflict")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-65")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "MSA-AL-IT-007-01")]
    public async Task AcknowledgeAlert_StaleWarningSeverity_ReturnsConflict()
    {
        await using var app = await ApiAsync();
        try
        {
            using var client = new HttpClient
            {
                BaseAddress = new(app.Urls.Single())
            };
            client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "ADMIN"));
            Guid id;
            await using (var db = new SmartPoolDbContext(options))
            {
                var repo = Repo(db);
                id = (await repo.RecordAsync(Event("WARNING"), default)).Alert.Id;
                Assert.Equal(id, (await repo.RecordAsync(Event("CRITICAL"), default)).Alert.Id);
            }

            var response = await client.PatchAsJsonAsync($"/api/alerts/{id}/acknowledge", new { expectedSeverity = "WARNING" });
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            using var conflict = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal("CRITICAL", conflict.RootElement.GetProperty("alert").GetProperty("severity").GetString());
            await using var verify = new SmartPoolDbContext(options);
            var warning = await verify.Warnings.AsNoTracking().SingleAsync(x => x.Id == id);
            Assert.Equal("PENDING", warning.Status);
            Assert.Equal("CRITICAL", warning.SeverityLevel);
            Assert.Null(warning.IncidentId);
            Assert.Empty(await verify.Incidents.ToListAsync());
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact(DisplayName = "MSA-AL-IT-008-01 | AcknowledgeAlert_ReviewedCriticalSeverity_ReturnsOK")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-65")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "MSA-AL-IT-008-01")]
    public async Task AcknowledgeAlert_ReviewedCriticalSeverity_ReturnsOK()
    {
        await using var app = await ApiAsync();
        try
        {
            using var client = new HttpClient
            {
                BaseAddress = new(app.Urls.Single())
            };
            client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "ADMIN"));
            Guid id;
            await using (var db = new SmartPoolDbContext(options))
            {
                var repo = Repo(db);
                id = (await repo.RecordAsync(Event("WARNING"), default)).Alert.Id;
                Assert.Equal(id, (await repo.RecordAsync(Event("CRITICAL"), default)).Alert.Id);
            }

            var response = await client.PatchAsJsonAsync($"/api/alerts/{id}/acknowledge", new { expectedSeverity = "CRITICAL" });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            await using var verify = new SmartPoolDbContext(options);
            var warning = await verify.Warnings.AsNoTracking().SingleAsync(x => x.Id == id);
            Assert.Equal("ACKNOWLEDGED", warning.Status);
            Assert.Equal("CRITICAL", warning.SeverityLevel);
            Assert.Equal(1, await verify.Incidents.CountAsync(x => x.WarningId == id));
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact(DisplayName = "MSA-AL-01-01 | GetAlertDetails_ExistingAlert_ReturnsOk")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "MSA-AL-01-01")]
    public async Task GetAlertDetails_ExistingAlert_ReturnsOk()
    {
        await using var app = await ApiAsync();
        using var client = new HttpClient
        {
            BaseAddress = new(app.Urls.Single())
        };
        client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "ADMIN"));
        Guid alertId;
        await using (var db = new SmartPoolDbContext(options))
            alertId = (await Repo(db).RecordAsync(Event("WARNING"), default)).Alert.Id;
        var response = await client.GetAsync($"/api/alerts/{alertId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()))
        {
            Assert.Equal(alertId, body.RootElement.GetProperty("id").GetGuid());
            Assert.Equal("WARNING", body.RootElement.GetProperty("severity").GetString());
        }

        await app.StopAsync();
    }

    [Fact(DisplayName = "MSA-AL-01-02 | GetAlertDetails_UnknownAlert_ReturnsNotFound")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "MSA-AL-01-02")]
    public async Task GetAlertDetails_UnknownAlert_ReturnsNotFound()
    {
        await using var app = await ApiAsync();
        using var client = new HttpClient
        {
            BaseAddress = new(app.Urls.Single())
        };
        client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "ADMIN"));
        var response = await client.GetAsync($"/api/alerts/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        await app.StopAsync();
    }

    [Fact(DisplayName = "MSA-AL-01-03 | GetAlertDetails_WithoutAuthentication_ReturnsUnauthorized")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "MSA-AL-01-03")]
    public async Task GetAlertDetails_WithoutAuthentication_ReturnsUnauthorized()
    {
        await using var app = await ApiAsync();
        Guid alertId;
        await using (var db = new SmartPoolDbContext(options))
            alertId = (await Repo(db).RecordAsync(Event("WARNING"), default)).Alert.Id;
        using var client = new HttpClient
        {
            BaseAddress = new(app.Urls.Single())
        };
        var response = await client.GetAsync($"/api/alerts/{alertId}");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        await app.StopAsync();
    }

    [Fact(DisplayName = "MSA-IN-01-01 | GetIncidentDetails_ExistingIncident_ReturnsOk")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "MSA-IN-01-01")]
    public async Task GetIncidentDetails_ExistingIncident_ReturnsOk()
    {
        await using var app = await ApiAsync();
        using var client = new HttpClient
        {
            BaseAddress = new(app.Urls.Single())
        };
        client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "LIFEGUARD"));
        var incidentId = Guid.NewGuid();
        var occurredAt = DateTime.UtcNow.AddMinutes(-10);
        await using (var db = new SmartPoolDbContext(options))
        {
            db.UserProfiles.Add(new UserProfile { UserId = userId, FullName = "Test Lifeguard" });
            db.Incidents.Add(new Incident { Id = incidentId, Title = "Rescue at main pool", Location = "Main Pool", Description = "A swimmer required assistance.", SeverityLevel = "EMERGENCY", Status = "In Progress", ReportedBy = userId, IncidentTime = occurredAt, ImageIncidents = "https://example.test/incident.jpg", CreatedAt = occurredAt, UpdatedAt = occurredAt, });
            await db.SaveChangesAsync();
        }

        var response = await client.GetAsync($"/api/safety-alerts/incidents/{incidentId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()))
        {
            var item = body.RootElement;
            Assert.Equal(incidentId, item.GetProperty("id").GetGuid());
            Assert.Equal("Main Pool", item.GetProperty("zone").GetString());
            Assert.Equal("In Progress", item.GetProperty("status").GetString());
            Assert.Equal("A swimmer required assistance.", item.GetProperty("description").GetString());
            Assert.Equal("Test Lifeguard", item.GetProperty("reportedByName").GetString());
            Assert.Equal("https://example.test/incident.jpg", item.GetProperty("imageIncidents").GetString());
        }

        await app.StopAsync();
    }

    [Fact(DisplayName = "MSA-IN-01-02 | GetIncidentDetails_UnknownIncident_ReturnsNotFound")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "MSA-IN-01-02")]
    public async Task GetIncidentDetails_UnknownIncident_ReturnsNotFound()
    {
        await using var app = await ApiAsync();
        using var client = new HttpClient
        {
            BaseAddress = new(app.Urls.Single())
        };
        client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "LIFEGUARD"));
        var response = await client.GetAsync($"/api/safety-alerts/incidents/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        await app.StopAsync();
    }

    [Fact(DisplayName = "MSA-IN-01-03 | GetIncidentDetails_SalesRole_ReturnsForbidden")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "MSA-IN-01-03")]
    public async Task GetIncidentDetails_SalesRole_ReturnsForbidden()
    {
        await using var app = await ApiAsync();
        var incidentId = Guid.NewGuid();
        await using (var db = new SmartPoolDbContext(options))
        {
            db.Incidents.Add(new Incident { Id = incidentId, Title = "Rescue at main pool", Location = "Main Pool", SeverityLevel = "EMERGENCY", Status = "In Progress", ReportedBy = userId, IncidentTime = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }

        using var client = new HttpClient
        {
            BaseAddress = new(app.Urls.Single())
        };
        client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "SALES"));
        var response = await client.GetAsync($"/api/safety-alerts/incidents/{incidentId}");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        await app.StopAsync();
    }

    [Theory]
    [InlineData("MSA-HI-01-01", "ADMIN")]
    [InlineData("MSA-HI-01-02", "Admin")]
    [InlineData("MSA-HI-01-03", "admin")]
    [InlineData("MSA-HI-01-04", "LIFEGUARD")]
    [InlineData("MSA-HI-01-05", "Lifeguard")]
    [InlineData("MSA-HI-01-06", "lifeguard")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-67")]
    [Trait("TestLevel", "Integration")]
    public async Task GetIncidentHistory_AllowedRole_ReturnsFilteredPage(string testCaseId, string role)
    {
        _ = testCaseId;
        await using var app = await ApiAsync();
        using var client = new HttpClient
        {
            BaseAddress = new(app.Urls.Single())
        };
        client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, role));
        var matchingId = Guid.NewGuid();
        var occurredAt = DateTime.UtcNow.AddMinutes(-5);
        await using (var db = new SmartPoolDbContext(options))
        {
            db.Incidents.AddRange(new Incident { Id = matchingId, Title = "Rescue at kids pool", Location = "Kids Pool", Description = "A swimmer required help.", SeverityLevel = "EMERGENCY", Status = "Pending", ReportedBy = userId, IncidentTime = occurredAt, CreatedAt = occurredAt, UpdatedAt = occurredAt, }, new Incident { Id = Guid.NewGuid(), Title = "Routine report", Location = "Main Pool", Description = "Unrelated incident.", SeverityLevel = "WARNING", Status = "Resolved", ReportedBy = userId, IncidentTime = occurredAt.AddMinutes(-1), CreatedAt = occurredAt, UpdatedAt = occurredAt, });
            await db.SaveChangesAsync();
        }

        var response = await client.GetAsync("/api/safety-alerts/incidents?zone=Kids%20Pool&status=Pending&pageNumber=1&pageSize=10");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()))
        {
            var root = body.RootElement;
            Assert.Equal(1, root.GetProperty("totalCount").GetInt32());
            Assert.Equal(1, root.GetProperty("pendingCount").GetInt32());
            Assert.Equal(matchingId, root.GetProperty("items")[0].GetProperty("id").GetGuid());
        }

        await app.StopAsync();
    }

    [Fact(DisplayName = "MSA-HI-01-07 | GetIncidentHistory_SalesRole_ReturnsForbidden")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-67")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "MSA-HI-01-07")]
    public async Task GetIncidentHistory_SalesRole_ReturnsForbidden()
    {
        await using var app = await ApiAsync();
        using var client = new HttpClient
        {
            BaseAddress = new(app.Urls.Single())
        };
        client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "SALES"));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/safety-alerts/incidents")).StatusCode);
        await app.StopAsync();
    }

    [Fact(DisplayName = "MSA-ACT-01-01 | ActivateRescue_LifeguardRequest_PersistsPendingIncident")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-66")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "MSA-ACT-01-01")]
    public async Task ActivateRescue_LifeguardRequest_PersistsPendingIncident()
    {
        await using var app = await ApiAsync();
        using var client = new HttpClient
        {
            BaseAddress = new(app.Urls.Single())
        };
        client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "LIFEGUARD"));
        var request = new
        {
            zone = "Main Pool",
            level = "EMERGENCY",
            description = "Rescue required"
        };
        var response = await client.PostAsJsonAsync("/api/safety-alerts/activate", request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var alertId = body.RootElement.GetProperty("alertId").GetGuid();
        Assert.Equal("Main Pool", body.RootElement.GetProperty("zone").GetString());
        await using var verify = new SmartPoolDbContext(options);
        var saved = await verify.Incidents.AsNoTracking().SingleAsync(x => x.Id == alertId);
        Assert.Equal("Cảnh báo cứu hộ: Main Pool", saved.Title);
        Assert.Equal("Pending", saved.Status);
        Assert.Equal("Rescue required", saved.Description);
        Assert.Equal("Main Pool", saved.Location);
        await app.StopAsync();
    }

    [Fact(DisplayName = "MSA-ACT-01-02 | ActivateRescue_WithoutAuthentication_ReturnsUnauthorized")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-66")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "MSA-ACT-01-02")]
    public async Task ActivateRescue_WithoutAuthentication_ReturnsUnauthorized()
    {
        await using var app = await ApiAsync();
        using var client = new HttpClient
        {
            BaseAddress = new(app.Urls.Single())
        };
        var response = await client.PostAsJsonAsync("/api/safety-alerts/activate", new { zone = "Main Pool", level = "EMERGENCY", description = "Rescue required" });
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        await using var verify = new SmartPoolDbContext(options);
        Assert.Empty(await verify.Incidents.ToListAsync());
        await app.StopAsync();
    }

    [Fact(DisplayName = "MSA-ACT-01-03 | ActivateRescue_SalesRole_ReturnsForbidden")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-66")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "MSA-ACT-01-03")]
    public async Task ActivateRescue_SalesRole_ReturnsForbidden()
    {
        await using var app = await ApiAsync();
        using var client = new HttpClient
        {
            BaseAddress = new(app.Urls.Single())
        };
        client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "SALES"));
        var response = await client.PostAsJsonAsync("/api/safety-alerts/activate", new { zone = "Main Pool", level = "EMERGENCY", description = "Rescue required" });
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        await using var verify = new SmartPoolDbContext(options);
        Assert.Empty(await verify.Incidents.ToListAsync());
        await app.StopAsync();
    }

    [Fact(DisplayName = "MSA-ACT-01-04 | ActivateRescue_BlankZone_ReturnsBadRequest")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-66")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "MSA-ACT-01-04")]
    public async Task ActivateRescue_BlankZone_ReturnsBadRequest()
    {
        await using var app = await ApiAsync();
        using var client = new HttpClient
        {
            BaseAddress = new(app.Urls.Single())
        };
        client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "LIFEGUARD"));
        var response = await client.PostAsJsonAsync("/api/safety-alerts/activate", new { zone = " ", level = "EMERGENCY", description = "Rescue required" });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await using var verify = new SmartPoolDbContext(options);
        Assert.Empty(await verify.Incidents.ToListAsync());
        await app.StopAsync();
    }
}
