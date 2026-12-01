using System.Text.Json.Serialization;
using MediatR;
using SmartPool.Application.Features.AccessControlPool.Contracts;

namespace SmartPool.Application.Features.AccessControlPool.Commands.UpdatePoolOperationalConfig
{
    public sealed record UpdatePoolOperationalConfigCommand(
        int? MaxCapacity,
        int? WarningThresholdPercent,
        string? MorningStartTime,
        string? MorningEndTime,
        string? AfternoonStartTime,
        string? AfternoonEndTime) : IRequest<PoolOperationalConfigActionResponse>
    {
        [JsonIgnore]
        public string AdminName { get; init; } = "Admin";
    }
}
