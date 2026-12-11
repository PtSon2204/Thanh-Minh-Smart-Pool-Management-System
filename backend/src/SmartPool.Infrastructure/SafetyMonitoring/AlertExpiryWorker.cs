using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SmartPool.Application.Features.SafetyMonitoring;
using SmartPool.Infrastructure.Persistence.DbContext;

namespace SmartPool.Infrastructure.SafetyMonitoring;

public sealed class AlertExpiryWorker(IServiceScopeFactory scopes, CameraAnalysisState state,
    TimeProvider clock, ILogger<AlertExpiryWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var tracker = new AlertExpiryTracker();
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<SmartPoolDbContext>();
                var service = scope.ServiceProvider.GetRequiredService<ISafetyMonitoringService>();
                var pending = await db.Warnings.AsNoTracking()
                    .Where(x => x.Status.ToUpper() == "PENDING" && x.CamId != null && x.RiskEpisode != null)
                    .ToListAsync(stoppingToken);
                tracker.Retain(pending.Select(x => x.Id).ToHashSet());
                foreach (var warning in pending)
                {
                    if (tracker.HasExpired(warning, state.Get(warning.CamId!.Value), clock.GetUtcNow().UtcDateTime))
                        await service.CancelExpiredAsync(warning.Id, warning.WarningTime, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Cannot expire pending live alerts; retrying.");
            }
            try { await Task.Delay(TimeSpan.FromMilliseconds(500), stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }
}
