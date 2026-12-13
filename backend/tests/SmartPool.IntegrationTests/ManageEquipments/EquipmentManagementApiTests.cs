using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using SmartPool.API.Controllers;
using SmartPool.API.Extensions;
using SmartPool.Application;
using SmartPool.Application.Interfaces.Services;
using SmartPool.Domain.Constants;
using SmartPool.Domain.Entities;
using SmartPool.Infrastructure;
using SmartPool.Infrastructure.Persistence.DbContext;

namespace SmartPool.IntegrationTests.ManageEquipments;

[Collection("Database")]
public sealed class EquipmentManagementApiTests
{
    #region Authorization (EM-AU-01 .. EM-AU-02)

    [Fact]
    [Trait("TestCaseId", "EM-AU-01")]
    public async Task UnauthenticatedRequestsToEquipmentsAndInspectionFormReturnUnauthorized()
    {
        await using var fixture = await Fixture.CreateAsync();

        Assert.Equal(HttpStatusCode.Unauthorized, (await fixture.Client.GetAsync("/api/equipments")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await fixture.Client.GetAsync("/api/equipment-inspections/form")).StatusCode);
    }

    [Fact]
    [Trait("TestCaseId", "EM-AU-02")]
    public async Task LifeguardCannotAccessAdminEquipmentListOrDetail()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Use("LIFEGUARD");

        Assert.Equal(HttpStatusCode.Forbidden, (await fixture.Client.GetAsync("/api/equipments")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await fixture.Client.GetAsync($"/api/equipments/{fixture.Pump.Id}")).StatusCode);
    }

    #endregion

    #region View Equipment List & Detail (EM-LS-01, EM-DE-01 .. EM-DE-03)

    [Fact]
    [Trait("TestCaseId", "EM-LS-01")]
    public async Task AdminCanSearchEquipmentListWithPagination()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Use("ADMIN");

        var listResponse = await fixture.Client.GetAsync($"/api/equipments?searchTerm={fixture.Suffix}&pageIndex=1&pageSize=10");

        Assert.Equal(HttpStatusCode.OK, listResponse.StatusCode);
        using var listJson = JsonDocument.Parse(await listResponse.Content.ReadAsStringAsync());
        Assert.Equal(2, listJson.RootElement.GetProperty("totalCount").GetInt32());
    }

    [Fact]
    [Trait("TestCaseId", "EM-DE-01")]
    public async Task AdminCanViewExistingEquipmentDetailAndMetadata()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Use("ADMIN");

        var detailResponse = await fixture.Client.GetAsync($"/api/equipments/{fixture.Pump.Id}");

        Assert.Equal(HttpStatusCode.OK, detailResponse.StatusCode);
        using var detailJson = JsonDocument.Parse(await detailResponse.Content.ReadAsStringAsync());
        Assert.Equal(fixture.Pump.Id, detailJson.RootElement.GetProperty("id").GetGuid());
        Assert.Equal(fixture.Pump.Name, detailJson.RootElement.GetProperty("name").GetString());
        Assert.Contains("2kW", detailJson.RootElement.GetProperty("metadata").GetString());
    }

    [Fact]
    [Trait("TestCaseId", "EM-DE-02")]
    public async Task MissingEquipmentDetailReturnsNotFound()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Use("ADMIN");

        var response = await fixture.Client.GetAsync($"/api/equipments/{Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    [Trait("TestCaseId", "EM-DE-03")]
    public async Task SoftDeletedEquipmentDetailReturnsNotFound()
    {
        await using var fixture = await Fixture.CreateAsync();
        var deletedId = await fixture.AddEquipmentAsync($"QA_EQ Deleted {fixture.Suffix}", "Pump", "Pool A", isDeleted: true);
        fixture.Use("ADMIN");

        var response = await fixture.Client.GetAsync($"/api/equipments/{deletedId}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    #endregion

    #region Create Equipment (EM-CR-01 .. EM-CR-02)

    [Fact]
    [Trait("TestCaseId", "EM-CR-01")]
    public async Task AdminCanCreateEquipmentWithLocationAndMetadata()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Use("ADMIN");

        var name = $"QA_EQ Created {fixture.Suffix}";
        var createResponse = await fixture.Client.PostAsJsonAsync("/api/equipments", new
        {
            name,
            category = "Pump",
            location = "Pool B",
            metadata = new { power = "1kW" }
        });

        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        var created = await createResponse.Content.ReadFromJsonAsync<EquipmentRecord>();
        Assert.NotNull(created);
        fixture.TrackEquipment(created.Id);

        await using var db = fixture.CreateContext();
        var saved = await db.Equipments.AsNoTracking().SingleAsync(x => x.Id == created.Id);
        Assert.Equal(name, saved.Name);
        Assert.Equal("Pump", saved.Category);
        Assert.Equal("Pool B", saved.Location);
        Assert.Equal("Active", saved.Status);
        Assert.False(saved.IsDeleted);
    }

    [Fact]
    [Trait("TestCaseId", "EM-CR-02")]
    public async Task AdminEquipmentCreationRejectsEmptyName()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Use("ADMIN");

        var invalidCreate = await fixture.Client.PostAsJsonAsync("/api/equipments", new
        {
            name = "",
            category = "Pump"
        });

        Assert.Equal(HttpStatusCode.BadRequest, invalidCreate.StatusCode);
    }

    #endregion

    #region Update Equipment (EM-UP-01 .. EM-UP-03)

    [Fact]
    [Trait("TestCaseId", "EM-UP-01")]
    public async Task AdminCanUpdateEquipmentFieldsAndMetadata()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Use("ADMIN");

        var updatedName = $"QA_EQ Pump Updated {fixture.Suffix}";
        var updateResponse = await fixture.Client.PutAsJsonAsync($"/api/equipments/{fixture.Pump.Id}", new
        {
            name = updatedName,
            category = "Pump",
            location = "Pool C",
            priorityLevel = "High",
            metadata = new { power = "3kW" }
        });

        Assert.Equal(HttpStatusCode.NoContent, updateResponse.StatusCode);
        await using var db = fixture.CreateContext();
        var saved = await db.Equipments.AsNoTracking().SingleAsync(x => x.Id == fixture.Pump.Id);
        Assert.Equal(updatedName, saved.Name);
        Assert.Equal("Pool C", saved.Location);
        Assert.Equal("High", saved.PriorityLevel);
        Assert.Contains("3kW", saved.Metadata);
    }

    [Fact]
    [Trait("TestCaseId", "EM-UP-02")]
    public async Task AdminEquipmentUpdateRejectsEmptyName()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Use("ADMIN");

        var response = await fixture.Client.PutAsJsonAsync($"/api/equipments/{fixture.Pump.Id}", new
        {
            name = "",
            category = "Pump"
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    [Trait("TestCaseId", "EM-UP-03")]
    public async Task AdminEquipmentUpdateReturnsNotFoundForMissingId()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Use("ADMIN");

        var response = await fixture.Client.PutAsJsonAsync($"/api/equipments/{Guid.NewGuid()}", new
        {
            name = "Missing",
            category = "Pump"
        });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    #endregion

    #region Activate / Deactivate Equipment (EM-ST-01 .. EM-ST-04)

    [Fact]
    [Trait("TestCaseId", "EM-ST-01")]
    public async Task AdminCanDeactivateEquipment()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Use("ADMIN");

        var response = await fixture.Client.PatchAsJsonAsync($"/api/equipments/{fixture.Pump.Id}/status", new
        {
            status = "Inactive"
        });

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        await using var db = fixture.CreateContext();
        Assert.Equal("Inactive", (await db.Equipments.AsNoTracking().SingleAsync(x => x.Id == fixture.Pump.Id)).Status);
    }

    [Fact]
    [Trait("TestCaseId", "EM-ST-02")]
    public async Task AdminCanReactivateEquipment()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Use("ADMIN");
        Assert.Equal(HttpStatusCode.NoContent,
            (await fixture.Client.PatchAsJsonAsync($"/api/equipments/{fixture.Pump.Id}/status", new { status = "Inactive" })).StatusCode);

        var response = await fixture.Client.PatchAsJsonAsync($"/api/equipments/{fixture.Pump.Id}/status", new
        {
            status = "Active"
        });

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        await using var db = fixture.CreateContext();
        Assert.Equal("Active", (await db.Equipments.AsNoTracking().SingleAsync(x => x.Id == fixture.Pump.Id)).Status);
    }

    [Fact]
    [Trait("TestCaseId", "EM-ST-03")]
    public async Task AdminSetStatusRejectsInvalidStatus()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Use("ADMIN");

        var response = await fixture.Client.PatchAsJsonAsync($"/api/equipments/{fixture.Pump.Id}/status", new
        {
            status = "Broken"
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    [Trait("TestCaseId", "EM-ST-04")]
    public async Task AdminSetStatusReturnsNotFoundForMissingId()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Use("ADMIN");

        var response = await fixture.Client.PatchAsJsonAsync($"/api/equipments/{Guid.NewGuid()}/status", new
        {
            status = "Active"
        });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    #endregion

    #region Equipment Checklist Form & Submission (EM-CL-01 .. EM-CL-03)

    [Fact]
    [Trait("TestCaseId", "EM-CL-01")]
    public async Task LifeguardCanViewDailyEquipmentChecklistForm()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Use("LIFEGUARD");

        var response = await fixture.Client.GetAsync("/api/equipment-inspections/form");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var form = await response.Content.ReadFromJsonAsync<InspectionFormResponse>();
        Assert.NotNull(form);
        Assert.NotNull(form.CurrentShiftId);
        Assert.Contains(form.Equipments, x => x.EquipmentId == fixture.Pump.Id);
        Assert.Contains(form.Equipments, x => x.EquipmentId == fixture.Filter.Id);
    }

    [Fact]
    [Trait("TestCaseId", "EM-CL-02")]
    public async Task LifeguardEmptyChecklistSubmissionIsRejected()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Use("LIFEGUARD");
        var form = await fixture.Client.GetFromJsonAsync<InspectionFormResponse>("/api/equipment-inspections/form");
        Assert.NotNull(form);

        var response = await fixture.Client.PostAsJsonAsync("/api/equipment-inspections", new
        {
            operationalTaskId = fixture.OperationalTaskId,
            shiftId = form.CurrentShiftId,
            notes = "empty",
            items = Array.Empty<object>()
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    [Trait("TestCaseId", "EM-CL-03")]
    public async Task LifeguardCanSubmitChecklistAndFlagFaultyEquipment()
    {
        await using var fixture = await Fixture.CreateAsync();

        var inspection = await fixture.SubmitFaultyInspectionAsync();

        Assert.Equal("HasIssues", inspection.OverallStatus);
        Assert.Equal(1, inspection.IssuesCount);
        await using var db = fixture.CreateContext();
        Assert.Equal("Maintenance", (await db.Equipments.AsNoTracking().SingleAsync(x => x.Id == fixture.Filter.Id)).Status);
        Assert.Equal("Active", (await db.Equipments.AsNoTracking().SingleAsync(x => x.Id == fixture.Pump.Id)).Status);
    }

    #endregion

    #region Checklist Detail & History (EM-CD-01, EM-HI-01 .. EM-HI-02)

    [Fact]
    [Trait("TestCaseId", "EM-CD-01")]
    public async Task ChecklistDetailIncludesFailedEquipmentNoteAndPendingStatus()
    {
        await using var fixture = await Fixture.CreateAsync();
        var inspection = await fixture.SubmitFaultyInspectionAsync();
        fixture.Use("LIFEGUARD");

        var date = fixture.InspectionDate.ToString("yyyy-MM-dd");
        var response = await fixture.Client.GetAsync($"/api/equipment-inspections?fromDate={date}&toDate={date}&overallStatus=HasIssues");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var row = Assert.Single(json.RootElement.GetProperty("items").EnumerateArray(),
            x => x.GetProperty("id").GetGuid() == inspection.Id);
        var issue = Assert.Single(row.GetProperty("items").EnumerateArray(),
            x => x.GetProperty("equipmentId").GetGuid() == fixture.Filter.Id);
        Assert.Equal("Pending", issue.GetProperty("resolutionStatus").GetString());
        Assert.Equal("Water leak", issue.GetProperty("note").GetString());
    }

    [Fact]
    [Trait("TestCaseId", "EM-HI-01")]
    public async Task ChecklistHistoryFiltersByDateAndHasIssuesStatus()
    {
        await using var fixture = await Fixture.CreateAsync();
        var inspection = await fixture.SubmitFaultyInspectionAsync();
        fixture.Use("ADMIN");

        var date = fixture.InspectionDate.ToString("yyyy-MM-dd");
        var matching = await fixture.Client.GetAsync($"/api/equipment-inspections?fromDate={date}&toDate={date}&overallStatus=HasIssues");
        Assert.Equal(HttpStatusCode.OK, matching.StatusCode);
        using (var json = JsonDocument.Parse(await matching.Content.ReadAsStringAsync()))
            Assert.Contains(json.RootElement.GetProperty("items").EnumerateArray(),
                x => x.GetProperty("id").GetGuid() == inspection.Id);

        var nonMatching = await fixture.Client.GetAsync($"/api/equipment-inspections?fromDate={date}&toDate={date}&overallStatus=Resolved");
        Assert.Equal(HttpStatusCode.OK, nonMatching.StatusCode);
        using (var json = JsonDocument.Parse(await nonMatching.Content.ReadAsStringAsync()))
            Assert.DoesNotContain(json.RootElement.GetProperty("items").EnumerateArray(),
                x => x.GetProperty("id").GetGuid() == inspection.Id);
    }

    [Fact]
    [Trait("TestCaseId", "EM-HI-02")]
    public async Task ChecklistHistoryFiltersResolvedInspections()
    {
        await using var fixture = await Fixture.CreateAsync();
        var inspection = await fixture.SubmitFaultyInspectionAsync();
        fixture.Use("ADMIN");
        var resolveResponse = await fixture.Client.PatchAsJsonAsync(
            $"/api/equipment-inspections/{inspection.Id}/items/{fixture.Filter.Id}/resolve",
            new
            {
                action = "Repaired",
                note = "Seal replaced",
                resolutionImageUrls = new[] { "https://example.test/fixed.jpg" }
            });
        Assert.Equal(HttpStatusCode.OK, resolveResponse.StatusCode);

        var date = fixture.InspectionDate.ToString("yyyy-MM-dd");
        var resolvedHistory = await fixture.Client.GetAsync($"/api/equipment-inspections?fromDate={date}&toDate={date}&overallStatus=Resolved");

        Assert.Equal(HttpStatusCode.OK, resolvedHistory.StatusCode);
        using var resolvedJson = JsonDocument.Parse(await resolvedHistory.Content.ReadAsStringAsync());
        var row = Assert.Single(resolvedJson.RootElement.GetProperty("items").EnumerateArray(),
            x => x.GetProperty("id").GetGuid() == inspection.Id);
        var item = Assert.Single(row.GetProperty("items").EnumerateArray(),
            x => x.GetProperty("equipmentId").GetGuid() == fixture.Filter.Id);
        Assert.Equal("Repaired", item.GetProperty("resolutionStatus").GetString());
    }

    #endregion

    #region Resolve Faulty Equipment (EM-RS-01 .. EM-RS-02)

    [Fact]
    [Trait("TestCaseId", "EM-RS-01")]
    public async Task LifeguardCannotResolveFaultyEquipment()
    {
        await using var fixture = await Fixture.CreateAsync();
        var inspection = await fixture.SubmitFaultyInspectionAsync();
        fixture.Use("LIFEGUARD");

        var response = await fixture.Client.PatchAsJsonAsync(
            $"/api/equipment-inspections/{inspection.Id}/items/{fixture.Filter.Id}/resolve",
            new
            {
                action = "Repaired",
                note = "Test non-admin",
                resolutionImageUrls = new[] { "https://example.test/fixed.jpg" }
            });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        await using var db = fixture.CreateContext();
        Assert.Equal("Maintenance", (await db.Equipments.AsNoTracking().SingleAsync(x => x.Id == fixture.Filter.Id)).Status);
    }

    [Fact]
    [Trait("TestCaseId", "EM-RS-02")]
    public async Task AdminCanConfirmFaultyEquipmentWasRepaired()
    {
        await using var fixture = await Fixture.CreateAsync();
        var inspection = await fixture.SubmitFaultyInspectionAsync();
        fixture.Use("ADMIN");

        var resolveResponse = await fixture.Client.PatchAsJsonAsync(
            $"/api/equipment-inspections/{inspection.Id}/items/{fixture.Filter.Id}/resolve",
            new
            {
                action = "Repaired",
                note = "Seal replaced",
                resolutionImageUrls = new[] { "https://example.test/fixed.jpg" }
            });

        Assert.Equal(HttpStatusCode.OK, resolveResponse.StatusCode);
        var resolved = await resolveResponse.Content.ReadFromJsonAsync<InspectionRecord>();
        Assert.NotNull(resolved);
        Assert.Equal("Resolved", resolved.OverallStatus);
        Assert.Equal("Repaired", Assert.Single(resolved.Items, x => x.EquipmentId == fixture.Filter.Id).ResolutionStatus);

        await using var db = fixture.CreateContext();
        Assert.Equal("Resolved", (await db.DailyInspections.AsNoTracking().SingleAsync(x => x.Id == inspection.Id)).OverallStatus);
        Assert.Equal("Active", (await db.Equipments.AsNoTracking().SingleAsync(x => x.Id == fixture.Filter.Id)).Status);
    }

    #endregion

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly DbContextOptions<SmartPoolDbContext> options;
        private readonly WebApplication app;
        private readonly User admin;
        private readonly User lifeguard;
        private readonly EmployeeShift assignment;
        private readonly List<Role> addedRoles;
        private readonly List<Guid> inspectionIds = [];
        private readonly List<Guid> equipmentIds = [];
        private readonly Dictionary<string, string> tokens;

        private Fixture(
            DbContextOptions<SmartPoolDbContext> options,
            WebApplication app,
            string suffix,
            DateOnly inspectionDate,
            User admin,
            User lifeguard,
            EmployeeShift assignment,
            Guid operationalTaskId,
            Equipment pump,
            Equipment filter,
            List<Role> addedRoles)
        {
            this.options = options;
            this.app = app;
            Suffix = suffix;
            InspectionDate = inspectionDate;
            this.admin = admin;
            this.lifeguard = lifeguard;
            this.assignment = assignment;
            OperationalTaskId = operationalTaskId;
            Pump = pump;
            Filter = filter;
            this.addedRoles = addedRoles;
            equipmentIds.AddRange([pump.Id, filter.Id]);
            Client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
            using var scope = app.Services.CreateScope();
            var tokenService = scope.ServiceProvider.GetRequiredService<IAccessTokenService>();
            tokens = new Dictionary<string, string>
            {
                ["ADMIN"] = tokenService.CreateToken(admin, "ADMIN").Token,
                ["LIFEGUARD"] = tokenService.CreateToken(lifeguard, "LIFEGUARD").Token
            };
        }

        public string Suffix { get; }
        public DateOnly InspectionDate { get; }
        public Guid OperationalTaskId { get; }
        public Equipment Pump { get; }
        public Equipment Filter { get; }
        public HttpClient Client { get; }

        public static async Task<Fixture> CreateAsync()
        {
            var options = await IntegrationTestDatabase.CreateOptionsAsync();
            await using var db = new SmartPoolDbContext(options);
            var suffix = Guid.NewGuid().ToString("N");
            var adminRole = await GetRoleAsync(db, "ADMIN");
            var lifeguardRole = await GetRoleAsync(db, "LIFEGUARD");
            var addedRoles = new[] { adminRole.Added ? adminRole.Role : null, lifeguardRole.Added ? lifeguardRole.Role : null }
                .Where(x => x is not null).Cast<Role>().ToList();
            var admin = TestUser(adminRole.Role, "eqadmin" + suffix);
            var lifeguard = TestUser(lifeguardRole.Role, "eqlifeguard" + suffix);
            var inspectionDate = new DateOnly(2085, 1, 1).AddDays(Random.Shared.Next(1, 10000));
            var employee = new Employee
            {
                UserId = lifeguard.Id,
                User = lifeguard,
                JoinDate = inspectionDate,
                Status = "Working"
            };
            var assignment = new EmployeeShift
            {
                Id = Guid.NewGuid(),
                EmployeeId = lifeguard.Id,
                ShiftId = FixedShifts.Morning.Id,
                WorkDate = inspectionDate,
                Status = "Scheduled"
            };
            var operationalTask = new PoolDutySchedule
            {
                Id = Guid.NewGuid(),
                TaskType = PoolDutyTaskTypes.EquipmentChecklist,
                InspectionWindow = PoolDutyInspectionWindows.Morning,
                DutyDate = inspectionDate,
                ShiftId = assignment.ShiftId,
                EmployeeShiftId = assignment.Id,
                AssignedEmployeeId = lifeguard.Id,
                ScheduledAtUtc = inspectionDate.ToDateTime(FixedShifts.Morning.StartTime, DateTimeKind.Utc).AddHours(-7),
                DueAtUtc = inspectionDate.ToDateTime(FixedShifts.Morning.EndTime, DateTimeKind.Utc).AddHours(-7),
                Status = "Scheduled",
                AssignmentType = "Manual",
                Revision = 1,
                CreatedBy = admin.Id
            };
            var pump = new Equipment
            {
                Id = Guid.NewGuid(),
                Name = $"QA_EQ Pump {suffix}",
                Category = "Pump",
                Location = "Pool A",
                PriorityLevel = "Critical",
                Metadata = "{\"power\":\"2kW\"}",
                Status = "Active",
                IsDeleted = false
            };
            var filter = new Equipment
            {
                Id = Guid.NewGuid(),
                Name = $"QA_EQ Filter {suffix}",
                Category = "Filter",
                Location = "Pool A",
                Status = "Active",
                IsDeleted = false
            };

            await db.PoolDutySchedules
                .Where(x => x.DutyDate == inspectionDate
                    && x.InspectionWindow == PoolDutyInspectionWindows.Morning
                    && x.TaskType == PoolDutyTaskTypes.EquipmentChecklist)
                .ExecuteDeleteAsync();

            db.Users.AddRange(admin, lifeguard);
            db.Employees.Add(employee);
            db.EmployeeShifts.Add(assignment);
            db.PoolDutySchedules.Add(operationalTask);
            db.Equipments.AddRange(pump, filter);
            await db.SaveChangesAsync();

            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = IntegrationTestDatabase.GetConnectionString(),
                ["ConnectionStrings:Redis"] = IntegrationTestSettings.RedisConnection,
                ["JwtSettings:SecretKey"] = "equipment-management-tests-signing-key-at-least-32-bytes",
                ["JwtSettings:Issuer"] = "equipment-management-tests",
                ["JwtSettings:Audience"] = "equipment-management-tests",
                ["JwtSettings:AccessTokenExpirationMinutes"] = "5",
                ["CloudinarySettings:ApiKey"] = "test",
                ["CloudinarySettings:ApiSecret"] = "test",
                ["CloudinarySettings:CloudName"] = "test"
            });
            builder.Services.AddApplicationServices(builder.Configuration);
            builder.Services.AddInfrastructureServices(builder.Configuration);
            builder.Services.AddApiAuthorization();
            builder.Services.AddControllers().AddApplicationPart(typeof(EquipmentsController).Assembly);
            builder.Services.RemoveAll<TimeProvider>();
            builder.Services.AddSingleton<TimeProvider>(new FixedTimeProvider(
                new DateTimeOffset(inspectionDate.ToDateTime(new TimeOnly(1, 0)), TimeSpan.Zero)));
            builder.Services.RemoveAll<IEmailService>();

            var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapControllers();
            await app.StartAsync();

            return new Fixture(options, app, suffix, inspectionDate, admin, lifeguard,
                assignment, operationalTask.Id, pump, filter, addedRoles);
        }

        public SmartPoolDbContext CreateContext() => new(options);
        public void TrackEquipment(Guid id) => equipmentIds.Add(id);

        public void Use(string roleKey)
        {
            Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens[roleKey]);
        }

        public async Task<Guid> AddEquipmentAsync(string name, string category, string location, bool isDeleted = false)
        {
            var id = Guid.NewGuid();
            equipmentIds.Add(id);
            await using var db = CreateContext();
            db.Equipments.Add(new Equipment
            {
                Id = id,
                Name = name,
                Category = category,
                Location = location,
                Status = "Active",
                IsDeleted = isDeleted
            });
            await db.SaveChangesAsync();
            return id;
        }

        public async Task<InspectionRecord> SubmitFaultyInspectionAsync()
        {
            Use("LIFEGUARD");
            var form = await Client.GetFromJsonAsync<InspectionFormResponse>("/api/equipment-inspections/form");
            Assert.NotNull(form);

            var submitResponse = await Client.PostAsJsonAsync("/api/equipment-inspections", new
            {
                operationalTaskId = OperationalTaskId,
                shiftId = form.CurrentShiftId,
                notes = $"Start of shift {Suffix}",
                items = new[]
                {
                    new
                    {
                        equipmentId = Filter.Id,
                        equipmentName = Filter.Name,
                        category = Filter.Category,
                        location = Filter.Location,
                        isPassed = false,
                        note = (string?)"Water leak",
                        priorityLevel = "Normal"
                    },
                    new
                    {
                        equipmentId = Pump.Id,
                        equipmentName = Pump.Name,
                        category = Pump.Category,
                        location = Pump.Location,
                        isPassed = true,
                        note = (string?)null,
                        priorityLevel = "Critical"
                    }
                }
            });

            Assert.Equal(HttpStatusCode.Created, submitResponse.StatusCode);
            var inspection = await submitResponse.Content.ReadFromJsonAsync<InspectionRecord>();
            Assert.NotNull(inspection);
            inspectionIds.Add(inspection.Id);
            return inspection;
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await app.StopAsync();
            await app.DisposeAsync();
            await using var db = CreateContext();
            await db.PoolDutySchedules
                .Where(x => x.Id == OperationalTaskId
                    || (x.DutyDate == InspectionDate && x.InspectionWindow == PoolDutyInspectionWindows.Morning))
                .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.DailyInspectionId, (Guid?)null));
            await db.DailyInspections.Where(x => inspectionIds.Contains(x.Id)).ExecuteDeleteAsync();
            await db.PoolDutySchedules
                .Where(x => x.Id == OperationalTaskId
                    || (x.DutyDate == InspectionDate && x.InspectionWindow == PoolDutyInspectionWindows.Morning))
                .ExecuteDeleteAsync();
            await db.EmployeeShifts.Where(x => x.Id == assignment.Id).ExecuteDeleteAsync();
            await db.StaffScheduleDeliveries
                .Where(x => x.EmployeeId == lifeguard.Id || x.RecipientId == admin.Id || x.RecipientId == lifeguard.Id)
                .ExecuteDeleteAsync();
            await db.Employees.Where(x => x.UserId == lifeguard.Id).ExecuteDeleteAsync();
            await db.Notifications.Where(x => x.UserId == admin.Id || x.UserId == lifeguard.Id).ExecuteDeleteAsync();
            await db.Equipments.Where(x => equipmentIds.Contains(x.Id) || x.Name.EndsWith(Suffix)).ExecuteDeleteAsync();
            await db.Users.Where(x => x.Id == admin.Id || x.Id == lifeguard.Id).ExecuteDeleteAsync();
            await db.Roles.Where(x => addedRoles.Select(role => role.Id).Contains(x.Id)).ExecuteDeleteAsync();
        }
    }

    private static async Task<(Role Role, bool Added)> GetRoleAsync(SmartPoolDbContext db, string name)
    {
        var role = await db.Roles.FirstOrDefaultAsync(x => x.Name == name);
        if (role is not null) return (role, false);
        role = new Role { Id = Guid.NewGuid(), Name = name, IsDeleted = false };
        db.Roles.Add(role);
        await db.SaveChangesAsync();
        return (role, true);
    }

    private static User TestUser(Role role, string username) => new()
    {
        Id = Guid.NewGuid(),
        Role = role,
        Username = username,
        PasswordHash = "test-only",
        Email = username + "@example.test",
        Phone = "09" + Guid.NewGuid().ToString("N")[..8],
        Status = "Active",
        IsDeleted = false
    };

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class EquipmentRecord
    {
        public Guid Id { get; set; }
    }

    private sealed class InspectionFormResponse
    {
        public List<InspectionFormItem> Equipments { get; set; } = [];
        public Guid? CurrentShiftId { get; set; }
    }

    private sealed class InspectionFormItem
    {
        public Guid EquipmentId { get; set; }
    }

    public sealed class InspectionRecord
    {
        public Guid Id { get; set; }
        public string OverallStatus { get; set; } = string.Empty;
        public int IssuesCount { get; set; }
        public List<InspectionItemRecord> Items { get; set; } = [];
    }

    public sealed class InspectionItemRecord
    {
        public Guid EquipmentId { get; set; }
        public string? ResolutionStatus { get; set; }
    }
}
