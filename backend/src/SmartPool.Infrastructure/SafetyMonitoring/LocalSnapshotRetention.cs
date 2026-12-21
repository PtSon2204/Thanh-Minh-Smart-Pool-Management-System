using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SmartPool.Application.Features.SafetyMonitoring;
using SmartPool.Infrastructure.Persistence.DbContext;

namespace SmartPool.Infrastructure.SafetyMonitoring;

// Local files are a short-lived delivery cache after durable cloud archival.
// A persisted deadline survives restart; age of the original JPEG is not a deadline.
public sealed class LocalSnapshotRetention(IServiceScopeFactory scopes, MonitoringFiles files,
    IOptions<MonitoringOptions> options, TimeProvider clock, ILogger logger)
{
    private sealed record Retirement(Guid AssetId, Guid AlertId, string CloudUrl,
        DateTimeOffset DeleteAfter, bool ExactArchive);
    private sealed record Candidate(Guid AssetId, Guid AlertId);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public Task ScheduleAsync(Guid assetId, Guid alertId, string cloudUrl, CancellationToken ct) =>
        ScheduleCoreAsync(assetId, alertId, cloudUrl, true, ct);

    private async Task ScheduleCoreAsync(Guid assetId, Guid alertId, string cloudUrl, bool exactArchive, CancellationToken ct)
    {
        if (!IsRemote(cloudUrl) || assetId == Guid.Empty || alertId == Guid.Empty)
            throw new ArgumentException("Retirement requires an archived HTTPS image and valid identities.");
        var path = files.PathFor($"{assetId:N}-retention.json");
        if (File.Exists(path))
        {
            var previous = JsonSerializer.Deserialize<Retirement>(await File.ReadAllTextAsync(path, ct), Json);
            if (previous is not null && previous.AlertId == alertId && previous.CloudUrl == cloudUrl) return;
        }
        var deadline = clock.GetUtcNow().AddSeconds(Math.Clamp(options.Value.LocalSnapshotRetentionSeconds, 30, 86400));
        var retirement = new Retirement(assetId, alertId, cloudUrl, deadline, exactArchive);
        var temporary = files.PathFor($"{assetId:N}-retention-{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(retirement, Json), ct);
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public async Task<int> SweepAsync(CancellationToken ct)
    {
        if (!Directory.Exists(files.Root)) return 0;
        var candidates = new List<Candidate>();
        foreach (var path in Directory.EnumerateFiles(files.Root, "*-owner.txt"))
        {
            ct.ThrowIfCancellationRequested();
            if (!Guid.TryParseExact(Path.GetFileName(path)[..^10], "N", out var asset)) continue;
            try
            {
                if (Guid.TryParse(await File.ReadAllTextAsync(path, ct), out var owner)) candidates.Add(new(asset, owner));
            }
            catch (IOException) { /* A concurrent completion/removal will be revisited. */ }
        }
        if (candidates.Count == 0) return 0;
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SmartPoolDbContext>();
        var owners = candidates.Select(x => x.AlertId).Distinct().ToArray();
        var warnings = await db.Warnings.AsNoTracking().Where(x => owners.Contains(x.Id))
            .Select(x => new { x.Id, x.ImageUrl, x.SnapshotStatus }).ToDictionaryAsync(x => x.Id, ct);
        var deleted = 0;
        foreach (var candidate in candidates)
        {
            if (deleted >= Math.Clamp(options.Value.LocalSnapshotCleanupBatchSize, 1, 4096)) break;
            if (!warnings.TryGetValue(candidate.AlertId, out var warning) || !IsRemote(warning.ImageUrl)
                || warning.SnapshotStatus != "COMPLETED") continue;
            var id = candidate.AssetId;
            var pending = files.PathFor($"{id:N}-pending-alert.json");
            var leasePath = pending + ".lock";
            FileStream? lease = null;
            try
            {
                // Same lease as the archive/publication worker, including across API instances.
                lease = new FileStream(leasePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                if (File.Exists(pending) || File.Exists(files.PathFor($"{id:N}-pending-alert.tmp"))) continue;
                var ownerPath = files.PathFor($"{id:N}-owner.txt");
                if (!File.Exists(ownerPath) || !Guid.TryParse(await File.ReadAllTextAsync(ownerPath, ct), out var owner)
                    || owner != candidate.AlertId) continue;
                var localUrl = LocalSnapshotUrl.For(owner, id);
                var marker = files.PathFor($"{id:N}-retention.json");
                var retirement = File.Exists(marker)
                    ? JsonSerializer.Deserialize<Retirement>(await File.ReadAllTextAsync(marker, ct), Json) : null;
                if (retirement is not null && (retirement.AssetId != id || retirement.AlertId != owner || !IsRemote(retirement.CloudUrl))) continue;
                var exact = retirement?.ExactArchive == true || LocalSnapshotUrl.IsArchivedAsset(warning.ImageUrl, id);
                var archivedUrl = retirement?.ExactArchive == true ? retirement.CloudUrl : warning.ImageUrl;
                if (exact && await db.Incidents.AnyAsync(x => x.ImageIncidents == localUrl, ct))
                {
                    // Repair old completed uploads without replacing a newer alert photo.
                    await scope.ServiceProvider.GetRequiredService<ISafetyMonitoringService>()
                        .ReplaceLocalSnapshotAsync(owner, localUrl, archivedUrl, ct);
                }
                if (await IsReferencedAsync(db, localUrl, ct)) continue;
                if (retirement is null)
                {
                    // Backfill existing uploaded files, granting a fresh grace period now.
                    await ScheduleCoreAsync(id, owner, warning.ImageUrl, exact, ct);
                    continue;
                }
                if (retirement.DeleteAfter > clock.GetUtcNow()) continue;
                // Refresh eligibility, not just the earlier batch view: escalation may be uploading.
                if (!await db.Warnings.AnyAsync(x => x.Id == owner && x.SnapshotStatus == "COMPLETED"
                        && x.ImageUrl.StartsWith("https://"), ct) || await IsReferencedAsync(db, localUrl, ct)) continue;
                File.Delete(files.PathFor($"{id:N}.jpg"));
                File.Delete(marker);
                // Keep the owner until metadata removal succeeds so partial IO
                // failures remain discoverable on the next sweep.
                File.Delete(ownerPath);
                deleted++;
            }
            catch (IOException) when (lease is null) { }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception)
            {
                logger.LogWarning("Local snapshot {SnapshotId} cleanup deferred; unresolved references/jobs are retained.", id);
            }
            finally
            {
                if (lease is not null)
                {
                    await lease.DisposeAsync();
                    try { File.Delete(leasePath); } catch (IOException) { }
                }
            }
        }
        if (deleted > 0) logger.LogInformation("Removed {Count} archived local snapshots after the retention period.", deleted);
        return deleted;
    }

    private static async Task<bool> IsReferencedAsync(SmartPoolDbContext db, string localUrl, CancellationToken ct) =>
        await db.Warnings.AnyAsync(x => x.ImageUrl.Contains(localUrl), ct)
        || await db.Incidents.AnyAsync(x => x.ImageIncidents != null && x.ImageIncidents.Contains(localUrl), ct);

    private static bool IsRemote(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;
}
