using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SmartPool.Application.Features.SafetyMonitoring;
using SmartPool.Infrastructure.Persistence.DbContext;

namespace SmartPool.IntegrationTests.SafetyMonitoring;

public sealed partial class SafetyMonitoringTests
{
    [LabelledModelFact("NORMAL", DisplayName = "SC64-ST-AI-001 | LabelledNormalVideo_RealInferenceTracksSwimmers_WithoutAlertsDuringDefinedInterval")]
    [Trait("SafetyScope", "true"), Trait("TestLevel", "System"), Trait("TestCaseId", "SC64-ST-AI-001"), Trait("UseCase", "SC-64")]
    public async Task LabelledNormalVideo_RealInferenceTracksSwimmers_WithoutAlertsDuringDefinedInterval() => await RunLabelledModelAsync("NORMAL");

    [LabelledModelFact("DROWNING", DisplayName = "SC64-ST-AI-002 | LabelledDrowningVideo_RealModelCreatesWarningThenCritical_WithSnapshotAndOperatorPopup")]
    [Trait("SafetyScope", "true"), Trait("TestLevel", "System"), Trait("TestCaseId", "SC64-ST-AI-002"), Trait("UseCase", "SC-64")]
    public async Task LabelledDrowningVideo_RealModelCreatesWarningThenCritical_WithSnapshotAndOperatorPopup() => await RunLabelledModelAsync("DROWNING");

    private async Task RunLabelledModelAsync(string kind)
    {
        var manifestPath = Environment.GetEnvironmentVariable($"SMARTPOOL_LABELLED_{kind}_MANIFEST")!;
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(manifestPath));
        var fixture = document.RootElement;
        Assert.Equal(kind, fixture.GetProperty("label").GetString());
        Assert.False(string.IsNullOrWhiteSpace(fixture.GetProperty("labelledBy").GetString()));
        foreach (var name in new[] { "video", "model" })
        {
            var file = Path.GetFullPath(fixture.GetProperty(name).GetString()!, RepositoryRoot());
            await using var stream = File.OpenRead(file);
            Assert.Equal(fixture.GetProperty(name + "Sha256").GetString()!.ToUpperInvariant(),
                Convert.ToHexString(await SHA256.HashDataAsync(stream)));
            if (name == "model") Assert.Equal(Path.GetFullPath(Path.Combine(RepositoryRoot(), "model/V7_best.onnx")), file);
        }
        var duration = fixture.GetProperty("testDurationSeconds").GetDouble();
        Assert.InRange(duration, 1, 300); // Bounded test configuration, not an approved latency SLO.
        Assert.True(fixture.GetProperty("endSeconds").GetDouble() > fixture.GetProperty("startSeconds").GetDouble());
        var uri = new Uri(fixture.GetProperty("rtspUrl").GetString()!);
        Assert.True(uri.IsLoopback && uri.Scheme == "rtsp" && string.IsNullOrEmpty(uri.UserInfo));
        var output = Path.Combine(Environment.GetEnvironmentVariable("SMARTPOOL_SAFETY_REPORT_ARTIFACTS")!, "labelled-" + kind.ToLowerInvariant());
        Directory.CreateDirectory(output);
        await File.WriteAllTextAsync(Path.Combine(output, "fixture.json"), fixture.GetRawText());
        await using var app = await ApiAsync(native: true, realCloudinary: kind == "DROWNING", simulator: uri);
        try
        {
            var token = await TokenAsync(app, "ADMIN");
            using var client = new HttpClient { BaseAddress = new(app.Urls.Single()) };
            client.DefaultRequestHeaders.Authorization = new("Bearer", token);
            var thresholds = await client.GetFromJsonAsync<SafetyThresholdsDto>("/api/thresholds/safety-monitoring");
            // Characterize and record the effective configuration; never lower it
            // to manufacture detections from an unsuitable clip.
            await File.WriteAllTextAsync(Path.Combine(output, "thresholds.json"), JsonSerializer.Serialize(thresholds));
            var start = new ProcessStartInfo("node") { UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
            start.ArgumentList.Add(Path.Combine(RepositoryRoot(), "backend/tests/SmartPool.IntegrationTests/SafetyMonitoring/Browser/safety-real-model.mjs"));
            using var browser = Process.Start(start)!;
            var stdout = browser.StandardOutput.ReadToEndAsync(); var stderr = browser.StandardError.ReadToEndAsync();
            await browser.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { root = RepositoryRoot(), apiBase = app.Urls.Single(),
                token, userId = apiUserIds["ADMIN"], output, fixture }));
            browser.StandardInput.Close();
            try { await browser.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(duration + 90)); }
            catch { if (!browser.HasExited) browser.Kill(true); throw; }
            var log = await stdout + await stderr;
            await File.WriteAllTextAsync(Path.Combine(output, "browser.log"), log);
            Assert.True(browser.ExitCode == 0, log);
            await using var db = new SmartPoolDbContext(options);
            if (kind == "NORMAL") Assert.Empty(await db.Warnings.ToListAsync());
            else
            {
                // Local image delivery precedes remote archival; wait for that phase separately.
                await EventuallyAsync(async () =>
                {
                    await using var archive = new SmartPoolDbContext(options);
                    return await archive.Warnings.AnyAsync(x => x.ImageUrl != null && x.ImageUrl.StartsWith("https://res.cloudinary.com/"));
                }, 180);
                var alert = Assert.Single(await db.Warnings.AsNoTracking().ToListAsync());
                Assert.Equal("CRITICAL", alert.SeverityLevel);
                Assert.NotNull(alert.RiskEpisode);
                Assert.Equal("COMPLETED", alert.SnapshotStatus);
                Assert.StartsWith("https://res.cloudinary.com/", alert.ImageUrl);
                Assert.Null(alert.VerifiedBy); Assert.Null(alert.IncidentId);
            }
            Assert.Empty(await db.Incidents.ToListAsync());
        }
        finally
        {
            await app.StopAsync();
            if (kind == "DROWNING")
            {
                // This isolated host owns every image URL in this database.
                await using var db = new SmartPoolDbContext(options);
                var urls = await db.Warnings.AsNoTracking().Select(x => x.ImageUrl).Distinct().ToListAsync();
                foreach (var url in urls.Where(x => x?.StartsWith("https://res.cloudinary.com/", StringComparison.Ordinal) == true))
                {
                    var segments = new Uri(url!).AbsolutePath.Split('/');
                    var index = Array.FindIndex(segments, x => System.Text.RegularExpressions.Regex.IsMatch(x, "^v[0-9]+$"));
                    Assert.True(index >= 0, "Cannot identify owned Cloudinary asset for cleanup.");
                    var publicId = string.Join('/', segments.Skip(index + 1));
                    publicId = publicId[..publicId.LastIndexOf('.')];
                    var removed = await app.Services.GetRequiredService<CloudinaryDotNet.Cloudinary>()
                        .DestroyAsync(new CloudinaryDotNet.Actions.DeletionParams(publicId));
                    Assert.True(removed.Error is null, "Dedicated Cloudinary test asset cleanup failed.");
                }
            }
        }
    }
}

public sealed class LabelledModelFactAttribute : FactAttribute
{
    public LabelledModelFactAttribute(string kind)
    {
        if (!File.Exists(Environment.GetEnvironmentVariable($"SMARTPOOL_LABELLED_{kind}_MANIFEST")))
            Skip = "Blocked: labelled video manifest with ground truth, checksums, loopback source and defined interval is unavailable.";
        else if (kind == "DROWNING" && new[] { "CLOUD_NAME", "API_KEY", "API_SECRET" }.Any(x =>
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SMARTPOOL_CLOUDINARY_TEST_" + x))))
            Skip = "Blocked: dedicated Cloudinary credentials are required for the declared complete real-model alert pipeline.";
    }
}
