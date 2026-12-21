using CloudinaryDotNet;
using CloudinaryDotNet.Actions;
using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SmartPool.Application.Features.SafetyMonitoring;

namespace SmartPool.Infrastructure.SafetyMonitoring;

public sealed partial class SnapshotUploadWorker
{
    private async Task RunArchiveQueueAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    foreach (var path in outbox.PendingFiles(uploadOnly: true))
                    {
                        PendingAlertSnapshot? job = null;
                        FileStream? lease = null;
                        try
                        {
                            lease = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                            job = await outbox.ReadAsync(path, ct);
                            if (!job.AlertRecorded || job.NextAttemptAt > DateTimeOffset.UtcNow) continue;
                            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                            timeout.CancelAfter(UploadTimeout);
                            var started = Stopwatch.GetTimestamp();
                            if (job.UploadedUrl == null)
                            {
                                job = job with { UploadedUrl = await UploadSnapshotAsync(job.Id, timeout.Token) };
                                await outbox.SaveAsync(job, ct);
                            }
                            using var scope = scopes.CreateScope();
                            await scope.ServiceProvider.GetRequiredService<ISafetyMonitoringService>()
                                .ReplaceLocalSnapshotAsync(job.Command.AlertId!.Value, job.Command.ImageUrl!, job.UploadedUrl, timeout.Token);
                            logger.LogInformation("Snapshot {SnapshotId} uploaded and linked in {UploadMs:F0} ms.", job.Id, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                            await retention.ScheduleAsync(job.Id, job.Command.AlertId.Value, job.UploadedUrl, ct);
                            // A durable deadline survives restart; cleanup rechecks DB/outbox first.
                            outbox.Complete(job.Id, keepImage: true);
                        }
                        catch (IOException) when (lease == null) { }
                        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                        catch (Exception) when (!ct.IsCancellationRequested)
                        {
                            if (job != null)
                            {
                                job = job.Defer(DateTimeOffset.UtcNow);
                                await outbox.SaveAsync(job, ct);
                                logger.LogWarning("Snapshot {SnapshotId} upload deferred; the published local image remains available.", job.Id);
                            }
                        }
                        finally
                        {
                            await ReleaseLeaseAsync(lease, path);
                        }
                    }
                }
                catch (Exception) when (!ct.IsCancellationRequested)
                {
                    logger.LogWarning("Snapshot archive outbox unavailable; retrying while local images remain available.");
                }
                await Task.Delay(200, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    private async Task<string> UploadSnapshotAsync(Guid assetId, CancellationToken ct)
    {
        var filename = $"{assetId:N}.jpg";
        var path = files.PathFor(filename);
        if (!File.Exists(path)) await renderer.RenderAsync(assetId, ct);
        await using var image = File.OpenRead(path);
        var uploaded = await cloudinary.UploadAsync(new ImageUploadParams
        {
            File = new FileDescription(filename, image),
            Folder = "smart-pool/incidents",
            PublicId = assetId.ToString("N"),
            Overwrite = true
        }, ct);
        if (uploaded.Error != null || uploaded.SecureUrl == null) throw new IOException("Snapshot upload failed.");
        return uploaded.SecureUrl.AbsoluteUri;
    }
}
