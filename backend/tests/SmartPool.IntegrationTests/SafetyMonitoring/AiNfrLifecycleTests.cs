using System.Diagnostics;
using System.Text.Json;
using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SmartPool.Infrastructure.Persistence.DbContext;
using SmartPool.Infrastructure.SafetyMonitoring;
using SmartPool.IntegrationTests.ManageEquipments;

namespace SmartPool.IntegrationTests.SafetyMonitoring;

public sealed partial class SafetyMonitoringTests
{
    [AiNfrFact, Trait("SafetyScope", "true"), Trait("TestLevel", "Integration"), Trait("AiNfr", "true")]
    public async Task AiNfr_BackendLifecycle_RestoresCameraAndBrowserWithoutReinsertingAlerts()
    {
        var output = Path.GetFullPath(Environment.GetEnvironmentVariable("SMARTPOOL_AI_NFR_OUTPUT")!);
        Assert.StartsWith(Path.GetFullPath(Path.Combine(RepositoryRoot(), "outputs")) + Path.DirectorySeparatorChar, output, StringComparison.OrdinalIgnoreCase);
        Directory.CreateDirectory(output);
        foreach (var name in new[] { "lifecycle-browser-ready.json", "lifecycle-server-restarted.json" }) File.Delete(Path.Combine(output, name));
        await using var source = await LocalRtspCamera.StartAsync(Environment.GetEnvironmentVariable("SMARTPOOL_CAMERA_TEST_FFMPEG")!);
        source.UseRealtimeClock = true;
        await using var remote = UploadEndpoint(context => { context.Response.StatusCode = 503; return Task.CompletedTask; });
        await remote.StartAsync();
        await using var first = await ApiAsync(native: true, simulator: new Uri(source.Url), configureTestServices: services =>
        {
            ConfigureUploadEndpoint(services, remote);
            services.PostConfigure<MonitoringOptions>(o => o.InferenceProviders = "CPUExecutionProvider");
        });
        var address = first.Urls.Single();
        using var http = new HttpClient { BaseAddress = new(address) };
        var token = await TokenAsync(first, "ADMIN"); http.DefaultRequestHeaders.Authorization = new("Bearer", token);
        using var created = await http.PostAsJsonAsync("/api/equipments", new { name = "AI NFR lifecycle camera", category = "Camera", location = "Owned restart fixture", cameraConnection = new { protocol = "RTSP", streamUrl = source.Url } });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var body = JsonDocument.Parse(await created.Content.ReadAsStringAsync()); var id = body.RootElement.GetProperty("id").GetGuid();
        var state = first.Services.GetRequiredService<CameraAnalysisState>();
        await EventuallyAsync(() => Task.FromResult(state.Get(id).FrameId != null), 90);
        // A controlled persistence fixture, never model accuracy evidence.
        Guid persistedId;
        await using (var db = new SmartPoolDbContext(options)) persistedId = (await Repo(db).RecordAsync(Event(id: id, episode: "nfr-lifecycle-controlled"), default)).Alert.Id;
        var start = new ProcessStartInfo("node") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(Path.Combine(RepositoryRoot(), "backend/tests/system/ai-nfr/browser.mjs"));
        using var browser = Process.Start(start)!;
        var stdout = browser.StandardOutput.ReadToEndAsync(); var stderr = browser.StandardError.ReadToEndAsync();
        await browser.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { root = RepositoryRoot(), apiBase = address, token, userId = apiUserIds["ADMIN"], output, cameraId = id, mode = "lifecycle" })); browser.StandardInput.Close();
        var recovered = false;var browserRecovered = false;var firstDisposed = false;double? recoverySeconds = null;
        try
        {
            await EventuallyAsync(() => Task.FromResult(File.Exists(Path.Combine(output, "lifecycle-browser-ready.json"))), 60);
            var clock = Stopwatch.StartNew();
            await first.StopAsync();await first.DisposeAsync();firstDisposed = true;
            await using var restarted = await ApiAsync(native: true, simulator: new Uri(source.Url), configureTestServices: services =>
            {
                ConfigureUploadEndpoint(services, remote);
                services.PostConfigure<MonitoringOptions>(o => o.InferenceProviders = "CPUExecutionProvider");
            }, configureTestRoutes: app => { app.Urls.Clear();app.Urls.Add(address); });
            try
            {
                var next = restarted.Services.GetRequiredService<CameraAnalysisState>();
                await EventuallyAsync(() => Task.FromResult(next.Get(id).FrameId != null), 90);
                recoverySeconds = clock.Elapsed.TotalSeconds;recovered = true;
                await using var verify = new SmartPoolDbContext(options);
                Assert.Equal(1, await verify.Warnings.CountAsync(x => x.Id == persistedId));
                Assert.Equal(0, await verify.Incidents.CountAsync());
                await File.WriteAllTextAsync(Path.Combine(output, "lifecycle-server-restarted.json"), JsonSerializer.Serialize(new { utc = DateTimeOffset.UtcNow, backendRecovered = true }));
                await browser.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(90));
                browserRecovered = browser.ExitCode == 0;
                Assert.True(browserRecovered, await stdout + await stderr);
            }
            finally { await restarted.StopAsync(); }
        }
        finally
        {
            if (!browser.HasExited) { browser.Kill(true);await browser.WaitForExitAsync(); }
            if (!firstDisposed) { await first.StopAsync();await first.DisposeAsync(); }
            await remote.StopAsync();
            await File.WriteAllTextAsync(Path.Combine(output, "lifecycle-recovery.json"), JsonSerializer.Serialize(new { recordedUtc = DateTimeOffset.UtcNow, backendRecovered = recovered, browserRecovered,
                recoverySeconds, persistedAlertId = persistedId, controlledPersistenceFixture = true, processRestart = false,
                level = "Application host/service recreation on the same socket and real PostgreSQL; not an OS process crash or model accuracy test", stdout = await stdout, stderr = await stderr }, new JsonSerializerOptions { WriteIndented = true }));
        }
    }
}
