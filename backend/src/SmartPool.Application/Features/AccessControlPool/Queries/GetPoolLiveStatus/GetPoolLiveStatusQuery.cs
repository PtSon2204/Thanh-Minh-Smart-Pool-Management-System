using MediatR;

namespace SmartPool.Application.Features.AccessControlPool.Queries.GetPoolLiveStatus
{
    public sealed record GetPoolLiveStatusQuery : IRequest<PoolLiveStatusResponse>;

    public sealed record PoolLiveStatusResponse(
        Guid Id,
        string PoolName,
        int MaxCapacity,
        int WarningThresholdPercent,
        string MorningStartTime,
        string MorningEndTime,
        string AfternoonStartTime,
        string AfternoonEndTime,
        string OperationalStatus,
        string EffectiveStatus,
        string? StatusReason,
        bool IsAutoSuspended,
        DateTime UpdatedAt,
        string? UpdatedBy,
        int CounterTicketsToday,
        int OnlineTicketsToday,
        int CurrentSwimmers,
        double OccupancyRate,
        bool IsCrowded,
        bool CanBookOnline,
        string CurrentShiftName);
}
