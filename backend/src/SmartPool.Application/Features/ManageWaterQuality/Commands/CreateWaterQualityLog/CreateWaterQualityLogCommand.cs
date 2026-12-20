using MediatR;
using SmartPool.Application.Features.ManageWaterQuality.Dtos;

namespace SmartPool.Application.Features.ManageWaterQuality.Commands.CreateWaterQualityLog;

public sealed class CreateWaterQualityLogCommand : IRequest<WaterQualityLogDto>
{
    public DateTime InspectionTime { get; set; } = DateTime.UtcNow;
    public decimal PhValue { get; set; }
    public decimal FreeChlorineMgL { get; set; }
    public bool? IsWaterClear { get; set; }
    public Guid? EquipmentId { get; set; }
    public Guid? OperationalTaskId { get; set; }
    public bool AdminExecutionConfirmed { get; set; }
    public long? ExpectedTaskRevision { get; set; }
    public Guid? ExpectedAssigneeId { get; set; }
    public string? Notes { get; set; }
    public List<string>? EvidenceImageUrls { get; set; }
}
