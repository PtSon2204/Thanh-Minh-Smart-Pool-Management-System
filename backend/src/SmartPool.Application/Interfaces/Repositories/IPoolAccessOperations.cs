using SmartPool.Application.Common.Models;
using SmartPool.Application.Features.AccessControlPool.Commands.ConfirmEntry;
using SmartPool.Application.Features.AccessControlPool.Commands.UpdatePoolOperationalConfig;
using SmartPool.Application.Features.AccessControlPool.Contracts;
using SmartPool.Application.Features.AccessControlPool.Queries.GetDailyEntrySummary;
using SmartPool.Application.Features.AccessControlPool.Queries.GetEntryHistory;
using SmartPool.Application.Features.AccessControlPool.Queries.GetPoolLiveStatus;
using SmartPool.Application.Features.AccessControlPool.Queries.LookupTicket;

namespace SmartPool.Application.Interfaces.Repositories
{

public interface IPoolAccessOperations
{
    Task<LookupTicketResponse> LookupAsync(string code, CancellationToken cancellationToken);

    Task<ConfirmEntryResponse> ConfirmAsync(
        string code,
        string inputMode,
        Guid operatorId,
        CancellationToken cancellationToken);

    Task<ConfirmEntryResponse> ConfirmAsync(
        string code,
        string inputMode,
        Guid operatorId,
        int entriesRequested,
        CancellationToken cancellationToken);

    Task<PagedResponse<GetEntryHistoryResponse>> GetHistoryAsync(
        GetEntryHistoryQuery query,
        CancellationToken cancellationToken);

    Task<GetDailyEntrySummaryResponse> GetDailySummaryAsync(DateOnly date, CancellationToken cancellationToken);

    Task<PoolLiveStatusResponse> GetLiveStatusAsync(CancellationToken cancellationToken);

    Task<PoolOperationalConfigActionResponse> UpdateOperationalConfigAsync(
        UpdatePoolOperationalConfigCommand command,
        CancellationToken cancellationToken);

    Task<PoolOperationalConfigActionResponse> ToggleMaintenanceAsync(
        string status,
        string? reason,
        string adminName,
        CancellationToken cancellationToken);
}
}
