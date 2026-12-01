using Microsoft.EntityFrameworkCore;
using SmartPool.Application.Interfaces.Repositories;
using SmartPool.Domain.Entities;
using SmartPool.Infrastructure.Persistence.DbContext;

namespace SmartPool.Infrastructure.Persistence.Repositories.Tickets;

public sealed class PoolOperationalConfigOperations(SmartPoolDbContext context) : IPoolOperationalConfigOperations
{
    private static readonly Guid DefaultConfigId = Guid.Parse("00000000-0000-0000-0000-000000000001");

    public async Task<PoolOperationalConfig?> GetAsync(CancellationToken cancellationToken = default)
    {
        return await context.PoolOperationalConfigs
            .AsNoTracking()
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<PoolOperationalConfig> GetOrCreateForUpdateAsync(CancellationToken cancellationToken = default)
    {
        var config = await context.PoolOperationalConfigs.FirstOrDefaultAsync(cancellationToken);
        if (config is not null)
            return config;

        config = new PoolOperationalConfig { Id = DefaultConfigId };
        context.PoolOperationalConfigs.Add(config);
        return config;
    }

    public async Task SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        await context.SaveChangesAsync(cancellationToken);
    }
}
