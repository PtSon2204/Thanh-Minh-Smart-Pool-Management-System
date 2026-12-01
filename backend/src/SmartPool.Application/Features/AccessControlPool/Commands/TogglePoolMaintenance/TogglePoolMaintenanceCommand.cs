using MediatR;
using SmartPool.Domain.Entities;

namespace SmartPool.Application.Features.AccessControlPool.Commands.TogglePoolMaintenance;

public sealed record TogglePoolMaintenanceCommand(
    string Status,
    string? Reason,
    string? UpdatedBy = null) : IRequest<TogglePoolMaintenanceResponse>;

public sealed record TogglePoolMaintenanceResponse(
    string Message,
    PoolOperationalConfig Config,
    bool AutoEmailTriggered,
    int RecipientCount);
