using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SmartPool.Application.Features.SafetyMonitoring;

namespace SmartPool.Infrastructure.SafetyMonitoring;

public sealed partial class SnapshotUploadWorker
{
    private async Task RunPublicationQueueAsync(CancellationToken ct, bool criticalOnly = false)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                try { if (await ProcessOnePublicationAsync(ct, criticalOnly)) continue; }
                catch (Exception) when (!ct.IsCancellationRequested) { logger.LogWarning("Snapshot outbox unavailable; retrying."); }
                await outbox.WaitForWorkAsync(ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    private async Task<bool> ProcessOnePublicationAsync(CancellationToken ct, bool criticalOnly = false)
    {
        foreach (var path in outbox.PendingFiles(uploadOnly: false))
        {
            FileStream? lease = null;
            PendingAlertSnapshot? job = null;
            var claimed = false;
            string? episodeKey = null;
            try
            {
                lease = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);// Giữ lease trên đĩa để tránh nhiều worker cùng xử lý một snapshot.
                job = await outbox.ReadAsync(path, ct);
                if (criticalOnly && job.Command.Decision.Severity != "CRITICAL") continue;
                if (job.NextAttemptAt > DateTimeOffset.UtcNow) continue;
                // A warning upload must not block a later critical snapshot.
                // RecordAsync serializes DB writes and rejects severity downgrades.
                var key = AlertSnapshotQueue.KeyFor(job.Command);
                if (!activeEpisodes.TryAdd(key, 0)) continue;
                episodeKey = key;
                claimed = true;
                var started = Stopwatch.GetTimestamp();
                using var scope = scopes.CreateScope();
                var repository = scope.ServiceProvider.GetRequiredService<ISafetyMonitoringService>();
                var target = await repository.PrepareSnapshotAsync(job.Command, ct);
                if (target == null)
                {
                    // Recover a crash after DB commit but before the outbox phase switch.
                    if (LocalSnapshotUrl.IsValid(job.Command.ImageUrl) && job.Command.AlertId is Guid previous)
                    {
                        AlertDto? saved = null;
                        try { saved = await repository.GetAsync(previous, Guid.Empty, true, ct); }
                        catch (KeyNotFoundException) { /* Concurrent episode winner may have another ID. */ }
                        if (saved?.ImageUrl == job.Command.ImageUrl)
                        {
                            await outbox.SaveAsync(job with { AlertRecorded = true, Attempts = 0, NextAttemptAt = default }, ct);
                            return true;
                        }
                    }
                    outbox.Complete(job.Id, keepImage: LocalSnapshotUrl.IsValid(job.Command.ImageUrl));
                    return true;
                }
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(UploadTimeout);
                if (string.IsNullOrWhiteSpace(job.Command.ImageUrl))
                {
                    // Persist the identity before rendering so restart/retry is idempotent.
                    job = job with { Command = job.Command with { AlertId = target } };
                    await outbox.SaveAsync(job, ct);
                    var renderStarted = Stopwatch.GetTimestamp();
                    if (!File.Exists(files.PathFor($"{job.Id:N}.jpg"))) await renderer.RenderAsync(job.Id, timeout.Token);
                    // Only a completely written rendered image is exposed by the API.
                    await File.WriteAllTextAsync(files.PathFor($"{job.Id:N}-owner.txt"), target.Value.ToString("D"), ct);
                    job = job with { Command = job.Command with { ImageUrl = LocalSnapshotUrl.For(target.Value, job.Id) } };
                    await outbox.SaveAsync(job, ct);
                    logger.LogInformation("Snapshot {SnapshotId} ready locally in {RenderMs:F0} ms.", job.Id, Stopwatch.GetElapsedTime(renderStarted).TotalMilliseconds);
                }
                else if (LocalSnapshotUrl.IsValid(job.Command.ImageUrl) && job.Command.AlertId != target)
                {
                    // A concurrent manual decision can rearm the episode while rendering.
                    await File.WriteAllTextAsync(files.PathFor($"{job.Id:N}-owner.txt"), target.Value.ToString("D"), ct);
                    job = job with { Command = job.Command with { AlertId = target,
                        ImageUrl = LocalSnapshotUrl.For(target.Value, job.Id) } };
                    await outbox.SaveAsync(job, ct);
                }
                // Application commits the image-backed alert and decides which events to publish.
                var recorded = await repository.RecordAsync(job.Command, timeout.Token);
                logger.LogInformation("Alert {AlertId} saved with image: source {Source}, processing {ProcessingMs:F0} ms, observation age {ObservationAgeMs:F0} ms.",
                    recorded.Alert.Id, job.Command.CameraId, Stopwatch.GetElapsedTime(started).TotalMilliseconds,
                    (DateTime.UtcNow - DateTime.SpecifyKind(job.Command.ObservedAt, DateTimeKind.Utc)).TotalMilliseconds);
                if (LocalSnapshotUrl.IsValid(job.Command.ImageUrl))
                {
                    // RecordAsync may return a concurrently created row for the same episode.
                    if (recorded.Alert.ImageUrl == job.Command.ImageUrl)
                    {
                        job = job with { AlertRecorded = true, Attempts = 0, NextAttemptAt = default,
                            Command = job.Command with { AlertId = recorded.Alert.Id } };
                        await outbox.SaveAsync(job, ct);
                    }
                    else outbox.Complete(job.Id);
                }
                else outbox.Complete(job.Id);
            }
            catch (IOException) when (lease == null) { /* Một worker khác đang giữ lease. */ }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception exception)
            {
                if (job != null)
                {
                    job = job.Defer(DateTimeOffset.UtcNow);
                    await outbox.SaveAsync(job, ct);
                    logger.LogWarning("Snapshot {SnapshotId} deferred ({FailureType}); no imageless alert was published.", job.Id, exception.GetType().Name);
                }
                else logger.LogWarning("Invalid snapshot outbox item; no alert was saved.");
            }
            finally
            {
                if (episodeKey != null) activeEpisodes.TryRemove(episodeKey, out _);
                await ReleaseLeaseAsync(lease, path);
            }
            if (claimed) return true;
        }
        return false;
    }
}
