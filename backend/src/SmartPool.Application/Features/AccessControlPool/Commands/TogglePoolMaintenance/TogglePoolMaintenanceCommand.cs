using System.Text.Json.Serialization;
using MediatR;
using SmartPool.Application.Features.AccessControlPool.Contracts;

namespace SmartPool.Application.Features.AccessControlPool.Commands.TogglePoolMaintenance
{
    public sealed record TogglePoolMaintenanceCommand(
        string Status,
        string? Reason) : IRequest<PoolOperationalConfigActionResponse>
    {
        [JsonIgnore]
        public string AdminName { get; init; } = "Admin";
    }
}
