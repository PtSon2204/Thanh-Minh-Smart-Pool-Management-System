using CloudinaryDotNet;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace SmartPool.Infrastructure.SafetyMonitoring;

// Publish image-backed alerts first; archive their images independently.
public sealed partial class SnapshotUploadWorker(IServiceScopeFactory scopes, MonitoringFiles files,
    AlertSnapshotQueue outbox, Cloudinary cloudinary, IOptions<MonitoringOptions> options,
    ILogger<SnapshotUploadWorker> logger) : BackgroundService
{
    private static readonly TimeSpan UploadTimeout = TimeSpan.FromSeconds(30);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> activeEpisodes = new();
    private readonly SnapshotRenderer renderer = new(files, options);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // One slow upload must not serialize alerts from every camera. Each item
        // still has its own filesystem lease, DB scope, timeout and durable retry.
        await Task.WhenAll(RunPublicationQueueAsync(stoppingToken), RunPublicationQueueAsync(stoppingToken),
            RunPublicationQueueAsync(stoppingToken, criticalOnly: true),
            RunArchiveQueueAsync(stoppingToken), RunArchiveQueueAsync(stoppingToken), RunLegacyAsync(stoppingToken));
    }

    private static async Task ReleaseLeaseAsync(FileStream? lease, string path)
    {
        if (lease is null) return;
        await lease.DisposeAsync();
        try { File.Delete(path + ".lock"); }
        catch (IOException) { /* Another worker has already acquired the lease. */ }
    }

    public override void Dispose()
    {
        base.Dispose();
        renderer.Dispose();
    }
}
