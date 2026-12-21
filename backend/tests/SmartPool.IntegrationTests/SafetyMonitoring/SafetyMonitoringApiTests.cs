using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SmartPool.API.Controllers;
using SmartPool.API.Extensions;
using SmartPool.Application.Features.SafetyMonitoring;
using SmartPool.Application;
using SmartPool.Application.Interfaces.Services;
using SmartPool.Domain.Entities;
using SmartPool.Infrastructure;
using SmartPool.Infrastructure.Persistence.DbContext;

namespace SmartPool.IntegrationTests.SafetyMonitoring;

public sealed partial class SafetyMonitoringTests
{
    private readonly Dictionary<string, Guid> apiUserIds = new();
    private async Task<WebApplication> ApiAsync(bool native = false, bool realCloudinary = false, Uri? simulator = null, string? snapshotPython = null,
        Action<IServiceCollection>? configureTestServices = null, Action<WebApplication>? configureTestRoutes = null)
    {
        await using var db = new SmartPoolDbContext(options);
        var role = await db.Roles.SingleOrDefaultAsync(x => x.Name == "ADMIN");
        if (role == null) { role = new Role { Id = Guid.NewGuid(), Name = "ADMIN", Permissions = "[]", IsDeleted = false }; db.Roles.Add(role); }
        var user = await db.Users.SingleAsync(x => x.Id == userId); user.RoleId = role.Id;
        await db.SaveChangesAsync();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = simulator == null ? null : "Testing" });
        builder.Logging.ClearProviders(); builder.WebHost.UseUrls("http://127.0.0.1:0");
        if (native) builder.Logging.AddConsole().AddFilter<Microsoft.Extensions.Logging.Console.ConsoleLoggerProvider>(
            (category, level) => (category == typeof(SmartPool.Infrastructure.SafetyMonitoring.LiveMonitoringWorker).FullName ||
                category == typeof(SmartPool.Infrastructure.SafetyMonitoring.CameraFrameSource).FullName) && level >= LogLevel.Warning);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = db.Database.GetConnectionString(),
            ["ConnectionStrings:Redis"] = "localhost:56679,abortConnect=false,connectTimeout=100,connectRetry=0,syncTimeout=100,asyncTimeout=100",
            ["JwtSettings:SecretKey"] = "safety-integration-tests-signing-key-at-least-32-bytes",
            ["JwtSettings:Issuer"] = "safety-tests", ["JwtSettings:Audience"] = "safety-tests", ["JwtSettings:AccessTokenExpirationMinutes"] = "5",
            ["CloudinarySettings:CloudName"] = "test", ["CloudinarySettings:ApiKey"] = "test", ["CloudinarySettings:ApiSecret"] = "test",
            ["SafetyMonitoring:Enabled"] = native.ToString(),
            ["SafetyMonitoring:PythonPath"] = snapshotPython ?? Environment.GetEnvironmentVariable("SMARTPOOL_SAFETY_TEST_PYTHON"),
            ["SafetyMonitoring:WorkerPath"] = Path.Combine(RepositoryRoot(), "backend", "ai", "worker.py"),
            ["SafetyMonitoring:ModelPath"] = Path.Combine(RepositoryRoot(), "model", "V7_best.onnx"),
            ["SafetyMonitoring:FontPath"] = Environment.GetEnvironmentVariable("SMARTPOOL_SAFETY_TEST_FONT"),
            ["SafetyMonitoring:StoragePath"] = Path.Combine(RepositoryRoot(), "backend", ".test-runtime", "jobs", database),
            ["CameraSettings:FfmpegPath"] = Environment.GetEnvironmentVariable("SMARTPOOL_CAMERA_TEST_FFMPEG")
        });
        // Test-only override: Windows/Docker may reserve part of the production
        // default UDP range. Do not change host exclusions or production options.
        if (Environment.GetEnvironmentVariable("SMARTPOOL_CAMERA_TEST_WEBRTC_PORT_START") is { Length: > 0 } startPort)
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> {
                ["CameraSettings:WebRtc:BindAddress"] = "127.0.0.1",
                ["CameraSettings:WebRtc:PortRangeStart"] = startPort,
                ["CameraSettings:WebRtc:PortRangeEnd"] = Environment.GetEnvironmentVariable("SMARTPOOL_CAMERA_TEST_WEBRTC_PORT_END") ?? "52127" });
        builder.Services.AddApplicationServices(builder.Configuration);
        if (simulator != null) builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> {
            ["CameraSettings:AllowedEndpoints:0:Host"] = simulator.DnsSafeHost,
            ["CameraSettings:AllowedEndpoints:0:Port"] = simulator.Port.ToString(),
            ["CameraSettings:AllowedEndpoints:0:Simulator"] = "true" });
        if (realCloudinary) builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> {
            ["CloudinarySettings:CloudName"] = Environment.GetEnvironmentVariable("SMARTPOOL_CLOUDINARY_TEST_CLOUD_NAME"),
            ["CloudinarySettings:ApiKey"] = Environment.GetEnvironmentVariable("SMARTPOOL_CLOUDINARY_TEST_API_KEY"),
            ["CloudinarySettings:ApiSecret"] = Environment.GetEnvironmentVariable("SMARTPOOL_CLOUDINARY_TEST_API_SECRET") });
        builder.Services.AddInfrastructureServices(builder.Configuration);
        builder.Services.AddApiAuthorization();
        builder.Services.AddCors(c => c.AddDefaultPolicy(p => p.SetIsOriginAllowed(o => o.StartsWith("http://127.0.0.1:", StringComparison.Ordinal))
            .AllowAnyHeader().AllowAnyMethod().AllowCredentials()));
        builder.Services.AddControllers().AddApplicationPart(typeof(CamerasController).Assembly);
        configureTestServices?.Invoke(builder.Services);
        var app = builder.Build();
        app.UseCors(); app.UseAuthentication(); app.UseAuthorization(); app.MapControllers(); app.MapHubs();
        configureTestRoutes?.Invoke(app);
        await app.StartAsync(); return app;
    }
    private static string RepositoryRoot()
    {
        var path = new DirectoryInfo(AppContext.BaseDirectory);
        while (path != null && !File.Exists(Path.Combine(path.FullName, "README.md"))) path = path.Parent;
        return path?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
    private async Task<string> TokenAsync(WebApplication app, string roleName)
    {
        await using var db = new SmartPoolDbContext(options);
        var role = await db.Roles.SingleOrDefaultAsync(x => x.Name == roleName);
        if (role == null) { role = new() { Id = Guid.NewGuid(), Name = roleName, IsDeleted = false, Permissions = "[]" }; db.Roles.Add(role); }
        var user = new User { Id = Guid.NewGuid(), RoleId = role.Id, Username = "api-" + Guid.NewGuid().ToString("N"), Status = "Active", IsDeleted = false };
        db.Users.Add(user); await db.SaveChangesAsync();
        apiUserIds[roleName] = user.Id;
        using var scope = app.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<IAccessTokenService>().CreateToken(user, roleName).Token;
    }

    [Theory]
    [InlineData("MSA-AL-IT-017-01", "/api/cameras")]
    [InlineData("MSA-AL-IT-017-02", "/api/alerts")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Integration")]
    public async Task GetSafetyResource_Anonymous_ReturnsUnauthorized(string testCaseId, string path)
    {
        _ = testCaseId;
        await using var app = await ApiAsync();
        using var client = new HttpClient
        {
            BaseAddress = new(app.Urls.Single())
        };
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(path)).StatusCode);
        await app.StopAsync();
    }

    [Theory]
    [InlineData("MSA-AL-IT-018-01", "/api/cameras")]
    [InlineData("MSA-AL-IT-018-02", "/api/alerts")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Integration")]
    public async Task GetSafetyResource_SalesRole_ReturnsForbidden(string testCaseId, string path)
    {
        _ = testCaseId;
        await using var app = await ApiAsync();
        using var client = new HttpClient
        {
            BaseAddress = new(app.Urls.Single())
        };
        client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "SALES"));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(path)).StatusCode);
        await app.StopAsync();
    }

    [Theory]
    [InlineData("MSA-AL-IT-019-01", "LIFEGUARD", "/api/alerts")]
    [InlineData("MSA-AL-IT-019-02", "LIFEGUARD", "/api/cameras")]
    [InlineData("MSA-AL-IT-019-03", "ADMIN", "/api/cameras")]
    [InlineData("MSA-AL-IT-019-04", "Admin", "/api/alerts")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Integration")]
    public async Task GetSafetyResource_AllowedRole_ReturnsOk(string testCaseId, string role, string path)
    {
        _ = testCaseId;
        await using var app = await ApiAsync();
        using var client = new HttpClient
        {
            BaseAddress = new(app.Urls.Single())
        };
        client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, role));
        using var response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var page = payload.RootElement;
        Assert.Equal(1, page.GetProperty("pageIndex").GetInt32());
        var items = page.GetProperty("items").EnumerateArray().ToArray();
        if (path == "/api/cameras")
        {
            Assert.Equal(1, page.GetProperty("totalCount").GetInt32());
            var camera = Assert.Single(items);
            Assert.Equal(cameraId, camera.GetProperty("id").GetGuid());
            Assert.Equal("Camera A", camera.GetProperty("name").GetString());
            Assert.Equal("Area A", camera.GetProperty("location").GetString());
            Assert.False(camera.TryGetProperty("streamUrl", out _));
            Assert.False(camera.TryGetProperty("password", out _));
        }
        else
        {
            Assert.Equal(0, page.GetProperty("totalCount").GetInt32());
            Assert.Empty(items);
        }
        await app.StopAsync();
    }

    [Theory]
    [InlineData("MSA-AL-IT-020-01", "/api/cameras?page=0")]
    [InlineData("MSA-AL-IT-020-02", "/api/alerts?status=invalid")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Integration")]
    public async Task GetSafetyResource_InvalidQuery_ReturnsBadRequest(string testCaseId, string path)
    {
        _ = testCaseId;
        await using var app = await ApiAsync();
        using var client = new HttpClient
        {
            BaseAddress = new(app.Urls.Single())
        };
        client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "ADMIN"));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(path)).StatusCode);
        await app.StopAsync();
    }

    [SafetyLegacyUiFact(DisplayName = "MSA-AL-AT-001-01 | SafetyBrowser_ConfiguredLegacyHarness_EnforcesOperatorAccess")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "MSA-AL-AT-001-01")]
    public async Task SafetyBrowser_ConfiguredLegacyHarness_EnforcesOperatorAccess()
    {
        await using var app = await ApiAsync();
        var uiScript = Environment.GetEnvironmentVariable("SMARTPOOL_SAFETY_UI_SCRIPT");
        if (!string.IsNullOrWhiteSpace(uiScript) && File.Exists(uiScript))
        {
            var adminToken = await TokenAsync(app, "ADMIN");
            var guardToken = await TokenAsync(app, "LIFEGUARD");
            var run = new ProcessStartInfo("node", uiScript)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var process = Process.Start(run)!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            await process.StandardInput.WriteLineAsync(System.Text.Json.JsonSerializer.Serialize(new { apiBase = app.Urls.Single(), adminToken, guardToken, adminId = apiUserIds["ADMIN"], guardId = apiUserIds["LIFEGUARD"], root = RepositoryRoot() }));
            process.StandardInput.Close();
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(90));
            Assert.True(process.ExitCode == 0, (await stdout) + (await stderr));
        }

        await app.StopAsync();
    }

    [Fact(DisplayName = "CFG-IT-001-01 | SaveSafetyThresholds_AdminRequest_CommitsVersionAndHotReloads")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-68")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "CFG-IT-001-01")]
    public async Task SaveSafetyThresholds_AdminRequest_CommitsVersionAndHotReloads()
    {
        await using var app = await ApiAsync();
        using var client = new HttpClient
        {
            BaseAddress = new(app.Urls.Single())
        };
        const string path = "/api/thresholds/safety-monitoring";
        // Admin sửa được: ghi DB (bảng đã có seed row sau migration) + version tăng.
        client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "ADMIN"));
        var before = await client.GetFromJsonAsync<JsonDocument>(path);
        var saved = await client.PutAsJsonAsync(path, new { confidenceThreshold = 0.75, warningRatio = 0.5, criticalRatio = 0.9, recoveryRatio = 0.2, criticalHoldSeconds = 3, recoveryHoldSeconds = 5, cooldownSeconds = 15, windowSeconds = 5, maxObservationGapSeconds = 3, minObservations = 3, });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var body = await saved.Content.ReadAsStringAsync();
        using var doc = System.Text.Json.JsonDocument.Parse(body);
        Assert.Equal("DATABASE", doc.RootElement.GetProperty("origin").GetString());
        Assert.True(doc.RootElement.GetProperty("version").GetInt32() > 0);
        Assert.NotEqual(before.RootElement.TryGetProperty("version", out var v) ? v.GetInt32() : 0, doc.RootElement.GetProperty("version").GetInt32());
        // GET sau PUT đọc lại đúng giá trị (nguồn DATABASE), và provider áp nóng lên RiskOptions dùng chung.
        using var scope = app.Services.CreateScope();
        var thresholds = scope.ServiceProvider.GetRequiredService<SmartPool.Application.Features.SafetyMonitoring.IRiskThresholds>();
        Assert.Equal(0.75, thresholds.Current.ConfidenceThreshold);
        var after = await client.GetFromJsonAsync<JsonDocument>(path);
        Assert.Equal("DATABASE", after.RootElement.GetProperty("origin").GetString());
        Assert.Equal(0.75, after.RootElement.GetProperty("confidenceThreshold").GetDouble());
        await app.StopAsync();
    }

    [Fact(DisplayName = "CFG-IT-002-01 | GetSafetyThresholds_Anonymous_ReturnsUnauthorized")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-68")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "CFG-IT-002-01")]
    public async Task GetSafetyThresholds_Anonymous_ReturnsUnauthorized()
    {
        await using var app = await ApiAsync();
        using var client = new HttpClient
        {
            BaseAddress = new(app.Urls.Single())
        };
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/thresholds/safety-monitoring")).StatusCode);
        await app.StopAsync();
    }

    [Fact(DisplayName = "CFG-IT-003-01 | GetSafetyThresholds_SalesRole_ReturnsForbidden")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-68")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "CFG-IT-003-01")]
    public async Task GetSafetyThresholds_SalesRole_ReturnsForbidden()
    {
        await using var app = await ApiAsync();
        using var client = new HttpClient
        {
            BaseAddress = new(app.Urls.Single())
        };
        client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "SALES"));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/thresholds/safety-monitoring")).StatusCode);
        await app.StopAsync();
    }

    [Fact(DisplayName = "CFG-IT-004-01 | GetSafetyThresholds_Lifeguard_ReturnsOK")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-68")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "CFG-IT-004-01")]
    public async Task GetSafetyThresholds_Lifeguard_ReturnsOK()
    {
        await using var app = await ApiAsync();
        using var client = new HttpClient
        {
            BaseAddress = new(app.Urls.Single())
        };
        client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "LIFEGUARD"));
        using var response = await client.GetAsync("/api/thresholds/safety-monitoring");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var payload = await response.Content.ReadFromJsonAsync<SafetyThresholdsDto>();
        Assert.NotNull(payload);
        await using var db = new SmartPoolDbContext(options);
        var stored = await db.SafetyMonitoringThresholds.AsNoTracking().SingleAsync();
        Assert.Equal(stored.ConfidenceThreshold, payload.ConfidenceThreshold);
        Assert.Equal(stored.WarningRatio, payload.WarningRatio);
        Assert.Equal(stored.CriticalRatio, payload.CriticalRatio);
        Assert.Equal(stored.RecoveryRatio, payload.RecoveryRatio);
        Assert.Equal(stored.Version, payload.Version);
        Assert.Equal("DATABASE", payload.Origin);
        Assert.True(payload.ToOptions().IsValid());
        await app.StopAsync();
    }

    [Fact(DisplayName = "CFG-IT-005-01 | SaveSafetyThresholds_Lifeguard_ReturnsForbidden")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-68")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "CFG-IT-005-01")]
    public async Task SaveSafetyThresholds_Lifeguard_ReturnsForbidden()
    {
        await using var app = await ApiAsync();
        using var client = new HttpClient
        {
            BaseAddress = new(app.Urls.Single())
        };
        client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "LIFEGUARD"));
        var before = await client.GetFromJsonAsync<SafetyThresholdsDto>("/api/thresholds/safety-monitoring");
        Assert.NotNull(before);
        var effectiveBefore = app.Services.GetRequiredService<IRiskThresholds>().Current.ToDto(0, "TEST");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync("/api/thresholds/safety-monitoring", new { confidenceThreshold = 0.7, warningRatio = 0.5, criticalRatio = 0.9, recoveryRatio = 0.2, criticalHoldSeconds = 3, recoveryHoldSeconds = 5, cooldownSeconds = 15, windowSeconds = 5, maxObservationGapSeconds = 3, minObservations = 3 })).StatusCode);
        var after = await client.GetFromJsonAsync<SafetyThresholdsDto>("/api/thresholds/safety-monitoring");
        Assert.Equal(before, after);
        Assert.Equal(effectiveBefore, app.Services.GetRequiredService<IRiskThresholds>().Current.ToDto(0, "TEST"));
        await using var db = new SmartPoolDbContext(options);
        var stored = await db.SafetyMonitoringThresholds.AsNoTracking().SingleAsync();
        Assert.Equal(before.Version, stored.Version);
        Assert.Equal(before.ConfidenceThreshold, stored.ConfidenceThreshold);
        await app.StopAsync();
    }

    [Fact(DisplayName = "CFG-IT-006-01 | SaveSafetyThresholds_ConfidenceAboveOne_ReturnsBadRequest")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-68")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "CFG-IT-006-01")]
    public async Task SaveSafetyThresholds_ConfidenceAboveOne_ReturnsBadRequest()
    {
        await using var app = await ApiAsync();
        using var client = new HttpClient
        {
            BaseAddress = new(app.Urls.Single())
        };
        client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "ADMIN"));
        const string path = "/api/thresholds/safety-monitoring";
        var before = await client.GetFromJsonAsync<SafetyThresholdsDto>(path);
        Assert.NotNull(before);
        var effectiveBefore = app.Services.GetRequiredService<IRiskThresholds>().Current.ToDto(0, "TEST");
        var invalid = await client.PutAsJsonAsync(path, new { confidenceThreshold = 1.5, warningRatio = 0.5, criticalRatio = 0.9, recoveryRatio = 0.2, criticalHoldSeconds = 3, recoveryHoldSeconds = 5, cooldownSeconds = 15, windowSeconds = 5, maxObservationGapSeconds = 3, minObservations = 3, });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var error = JsonDocument.Parse(await invalid.Content.ReadAsStringAsync());
        Assert.False(string.IsNullOrWhiteSpace(error.RootElement.GetProperty("message").GetString()));
        Assert.Equal(before, await client.GetFromJsonAsync<SafetyThresholdsDto>(path));
        Assert.Equal(effectiveBefore, app.Services.GetRequiredService<IRiskThresholds>().Current.ToDto(0, "TEST"));
        await using var db = new SmartPoolDbContext(options);
        var stored = await db.SafetyMonitoringThresholds.AsNoTracking().SingleAsync();
        Assert.Equal(before.Version, stored.Version);
        Assert.Equal(before.ConfidenceThreshold, stored.ConfidenceThreshold);
        await app.StopAsync();
    }

    [CloudinarySafetyFact(DisplayName = "SC-IT-003-01 | Snapshot_RealCloudinary_BackgroundRenderAndUpload_UpdateConfirmedIncident")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "SC-IT-003-01")]
    public async Task Snapshot_RealCloudinary_BackgroundRenderAndUpload_UpdateConfirmedIncident()
    {
        await using var app = await ApiAsync(realCloudinary: true);
        var id = Guid.Empty;
        Guid? snapshotAssetId = null;
        var pipelineCompleted = false;
        try
        {
            await using var db = new SmartPoolDbContext(options);
            var command = Event("CRITICAL")with
            {
                ImageUrl = null
            };
            Assert.Empty(await db.Warnings.ToListAsync());
            var outbox = app.Services.GetRequiredService<SmartPool.Infrastructure.SafetyMonitoring.AlertSnapshotQueue>();
            Assert.True(await outbox.StageAsync(command, await File.ReadAllBytesAsync(Path.Combine(RepositoryRoot(), "frontend/thanh-minh-smart-pool/src/assets/anh-be-boi.jpg")), default));
            snapshotAssetId = (await outbox.ReadAsync(Assert.Single(outbox.PendingFiles()), default)).Id;
            // The durable worker retries transient upload faults with a 30 s upload
            // timeout, ~2 s poll and a 2^n s backoff capped at 60 s. The poll window
            // must outlive several retry rounds so one transient blip cannot starve it.
            var deadline = DateTime.UtcNow.AddSeconds(180);
            Warning? warning;
            do
            {
                await Task.Delay(1000);
                warning = await db.Warnings.AsNoTracking().SingleOrDefaultAsync();
            }
            while (DateTime.UtcNow < deadline && warning?.ImageUrl?.StartsWith("https://res.cloudinary.com/", StringComparison.Ordinal) != true);
            if (warning?.ImageUrl?.StartsWith("https://res.cloudinary.com/", StringComparison.Ordinal) != true)
            {
                // Preserve the durable outbox state as evidence before failing.
                var diagnostics = Path.Combine(Environment.GetEnvironmentVariable("SMARTPOOL_SAFETY_REPORT_ARTIFACTS") ?? Path.Combine(RepositoryRoot(), "backend", ".test-runtime"), "cloudinary-timeout.json");
                Directory.CreateDirectory(Path.GetDirectoryName(diagnostics)!);
                var pending = new Dictionary<string, object?>(StringComparer.Ordinal);
                foreach (var path in outbox.PendingFiles())
                {
                    var job = await outbox.ReadAsync(path, default);
                    pending[Path.GetFileName(path)] = new
                    {
                        job.Attempts,
                        nextAttemptAt = job.NextAttemptAt.ToString("O")
                    };
                }

                await File.WriteAllTextAsync(diagnostics, System.Text.Json.JsonSerializer.Serialize(new { waitedSeconds = 180, outbox = pending, warnings = await db.Warnings.CountAsync(), credentialSource = "SMARTPOOL_CLOUDINARY_TEST_* environment variables" }));
            }

            Assert.NotNull(warning);
            id = warning.Id;
            Assert.Equal("COMPLETED", warning.SnapshotStatus);
            Assert.StartsWith("https://res.cloudinary.com/", warning.ImageUrl);
            // Independent public delivery verification, not just an SDK response URL.
            using (var delivery = new HttpClient
            {
                Timeout = TimeSpan.FromSeconds(30)
            }

            )
            {
                using var downloaded = await delivery.GetAsync(warning.ImageUrl);
                Assert.Equal(HttpStatusCode.OK, downloaded.StatusCode);
                Assert.StartsWith("image/", downloaded.Content.Headers.ContentType?.MediaType);
                var bytes = await downloaded.Content.ReadAsByteArrayAsync();
                var decode = new ProcessStartInfo(Environment.GetEnvironmentVariable("SMARTPOOL_SAFETY_TEST_PYTHON")!)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                decode.ArgumentList.Add("-c");
                decode.ArgumentList.Add("import sys,cv2,numpy as np; a=cv2.imdecode(np.frombuffer(sys.stdin.buffer.read(),np.uint8),cv2.IMREAD_COLOR); assert a is not None and a.shape[0]>0 and a.shape[1]>0; print(str(a.shape[1])+'x'+str(a.shape[0]))");
                using var decoder = Process.Start(decode)!;
                var output = decoder.StandardOutput.ReadToEndAsync();
                var error = decoder.StandardError.ReadToEndAsync();
                await decoder.StandardInput.BaseStream.WriteAsync(bytes);
                decoder.StandardInput.Close();
                await decoder.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
                Assert.Equal(0, decoder.ExitCode);
                Assert.Matches(@"^\d+x\d+", await output);
                Assert.Empty(await error);
            }

            await Repo(db).HandleAsync(id, "ACKNOWLEDGED", userId, true, default);
            Assert.Equal(warning.ImageUrl, (await db.Incidents.AsNoTracking().SingleAsync(x => x.WarningId == id)).ImageIncidents);
            Assert.Equal(1, await db.Incidents.CountAsync());
            pipelineCompleted = true;
        }
        finally
        {
            await app.StopAsync();
            if (snapshotAssetId is Guid assetId)
            {
                try
                {
                    var cleanup = await app.Services.GetRequiredService<CloudinaryDotNet.Cloudinary>().DestroyAsync(new CloudinaryDotNet.Actions.DeletionParams($"smart-pool/incidents/{assetId:N}"));
                    if (pipelineCompleted)
                        Assert.True(cleanup.Error == null, "Cloudinary test asset cleanup failed.");
                    else if (cleanup.Error != null && Environment.GetEnvironmentVariable("SMARTPOOL_SAFETY_REPORT_ARTIFACTS")is { Length: > 0 } artifactDirectory)
                    {
                        // Preserve the original pipeline assertion rather than masking
                        // an authentication/render failure with the cleanup failure.
                        Directory.CreateDirectory(artifactDirectory);
                        await File.WriteAllTextAsync(Path.Combine(artifactDirectory, "cloudinary-cleanup.json"), System.Text.Json.JsonSerializer.Serialize(new { cleanupFailed = true, status = cleanup.StatusCode.ToString(), credentialsPrinted = false }));
                    }
                }
                catch (Exception failure)when (!pipelineCompleted)
                {
                    if (Environment.GetEnvironmentVariable("SMARTPOOL_SAFETY_REPORT_ARTIFACTS")is { Length: > 0 } artifactDirectory)
                    {
                        Directory.CreateDirectory(artifactDirectory);
                        await File.WriteAllTextAsync(Path.Combine(artifactDirectory, "cloudinary-cleanup.json"), System.Text.Json.JsonSerializer.Serialize(new { cleanupFailed = true, failureType = failure.GetType().Name, credentialsPrinted = false }));
                    }
                }
            }
        }
    }
}

public sealed class NativeSafetyFactAttribute : FactAttribute
{
    public NativeSafetyFactAttribute()
    {
        if (!File.Exists(Environment.GetEnvironmentVariable("SMARTPOOL_SAFETY_TEST_PYTHON")) ||
            !File.Exists(Environment.GetEnvironmentVariable("SMARTPOOL_SAFETY_TEST_FFPROBE")) ||
            !File.Exists(Environment.GetEnvironmentVariable("SMARTPOOL_CAMERA_TEST_FFMPEG")))
            Skip = "Requires local ONNX/Python and FFmpeg/FFprobe; set SMARTPOOL_SAFETY_TEST_* and SMARTPOOL_CAMERA_TEST_FFMPEG.";
    }
}

public sealed class CloudinarySafetyFactAttribute : FactAttribute
{
    public CloudinarySafetyFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SMARTPOOL_CLOUDINARY_TEST_CLOUD_NAME")) ||
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SMARTPOOL_CLOUDINARY_TEST_API_KEY")) ||
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SMARTPOOL_CLOUDINARY_TEST_API_SECRET")) ||
            !File.Exists(Environment.GetEnvironmentVariable("SMARTPOOL_SAFETY_TEST_PYTHON")))
            Skip = "Requires an explicitly configured Cloudinary test account and Python snapshot renderer.";
    }
}
