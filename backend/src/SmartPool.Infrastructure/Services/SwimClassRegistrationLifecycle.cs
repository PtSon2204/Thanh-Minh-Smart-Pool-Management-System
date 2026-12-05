using Microsoft.EntityFrameworkCore;
using SmartPool.Infrastructure.Persistence.DbContext;

namespace SmartPool.Infrastructure.Services;

public static class SwimClassRegistrationLifecycle
{
    public static async Task<int> ActivateReadyAsync(SmartPoolDbContext context, DateTime nowUtc,
        CancellationToken cancellationToken = default)
    {
        var classIds = await context.SwimClasses.AsNoTracking()
            .Where(item => item.Status == "Registering" && item.RegistrationEndAt <= nowUtc)
            .Select(item => item.Id).ToListAsync(cancellationToken);
        var activated = 0;
        foreach (var classId in classIds)
        {
            await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
            var key = $"swim-class:{classId:D}";
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", cancellationToken);
            activated += await context.SwimClasses
                .Where(item => item.Id == classId && item.Status == "Registering" &&
                    item.RegistrationEndAt <= nowUtc)
                .ExecuteUpdateAsync(update => update
                    .SetProperty(item => item.Status, "Active")
                    .SetProperty(item => item.UpdatedAt, nowUtc), cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        return activated;
    }
}
