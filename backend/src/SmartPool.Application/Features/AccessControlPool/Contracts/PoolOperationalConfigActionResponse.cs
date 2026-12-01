using SmartPool.Domain.Entities;

namespace SmartPool.Application.Features.AccessControlPool.Contracts
{
    public sealed record PoolOperationalConfigActionResponse(string Message, PoolOperationalConfig Config);
}
