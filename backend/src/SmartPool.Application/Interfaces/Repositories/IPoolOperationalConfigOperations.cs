using SmartPool.Domain.Entities;

namespace SmartPool.Application.Interfaces.Repositories;

/// <summary>
/// Truy xuất và cập nhật cấu hình vận hành duy nhất của bể bơi (PoolOperationalConfigs).
/// </summary>
public interface IPoolOperationalConfigOperations
{
    Task<PoolOperationalConfig?> GetAsync(CancellationToken cancellationToken = default);
    Task<PoolOperationalConfig> GetOrCreateForUpdateAsync(CancellationToken cancellationToken = default);
    Task SaveChangesAsync(CancellationToken cancellationToken = default);
}
