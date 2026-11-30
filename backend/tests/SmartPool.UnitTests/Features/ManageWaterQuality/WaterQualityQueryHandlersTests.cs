using Moq;
using SmartPool.Application.Common.Models;
using SmartPool.Application.Features.ManageWaterQuality.Dtos;
using SmartPool.Application.Features.ManageWaterQuality.Queries.GetPoolDutyOptions;
using SmartPool.Application.Features.ManageWaterQuality.Queries.GetWaterQualityAnalytics;
using SmartPool.Application.Features.ManageWaterQuality.Queries.GetWaterQualityLogById;
using SmartPool.Application.Features.ManageWaterQuality.Queries.GetWaterQualityLogs;
using SmartPool.Application.Features.ManageWaterQuality.Services;
using SmartPool.Application.Interfaces.Repositories;
using Xunit;

namespace SmartPool.UnitTests.Features.ManageWaterQuality;

public sealed class WaterQualityQueryHandlersTests
{
    private readonly Mock<IWaterQualityOperations> _operationsMock = new();

    [Fact(DisplayName = "UTC_WQQ01 (N) - GetWaterQualityLogsHandler -> Trả về danh sách lịch sử đo nước phân trang")]
    public async Task UTC_WQQ01_GetWaterQualityLogs_ReturnsPagedResponse()
    {
        var query = new GetWaterQualityLogsQuery
        {
            PageIndex = 1,
            PageSize = 10,
            Status = WaterQualityConstants.StatusWarning
        };

        var expected = new PagedResponse<WaterQualityLogDto>
        {
            PageIndex = 1,
            PageSize = 10,
            TotalCount = 1,
            Items =
            [
                new WaterQualityLogDto
                {
                    Id = Guid.NewGuid(),
                    PhValue = 7.0m,
                    FreeChlorineMgL = 1.5m,
                    Status = WaterQualityConstants.StatusWarning
                }
            ]
        };

        _operationsMock
            .Setup(o => o.GetWaterQualityLogsAsync(query, It.IsAny<CancellationToken>()))
            .ReturnsAsync(expected);

        var handler = new GetWaterQualityLogsHandler(_operationsMock.Object);
        var result = await handler.Handle(query, CancellationToken.None);

        Assert.Equal(1, result.TotalCount);
        Assert.Single(result.Items);
        Assert.Equal(WaterQualityConstants.StatusWarning, result.Items[0].Status);
    }

    [Fact(DisplayName = "UTC_WQQ02 (N/A) - GetWaterQualityLogByIdHandler -> Trả về chi tiết phiếu khi tồn tại và null khi không tìm thấy")]
    public async Task UTC_WQQ02_GetWaterQualityLogById_ReturnsDtoOrNull()
    {
        var existingId = Guid.NewGuid();
        var missingId = Guid.NewGuid();
        var dto = new WaterQualityLogDto { Id = existingId, PhValue = 7.4m, FreeChlorineMgL = 1.8m };

        _operationsMock.Setup(o => o.GetWaterQualityLogByIdAsync(existingId, It.IsAny<CancellationToken>())).ReturnsAsync(dto);
        _operationsMock.Setup(o => o.GetWaterQualityLogByIdAsync(missingId, It.IsAny<CancellationToken>())).ReturnsAsync((WaterQualityLogDto?)null);

        var handler = new GetWaterQualityLogByIdHandler(_operationsMock.Object);

        var found = await handler.Handle(new GetWaterQualityLogByIdQuery(existingId), CancellationToken.None);
        var notFound = await handler.Handle(new GetWaterQualityLogByIdQuery(missingId), CancellationToken.None);

        Assert.NotNull(found);
        Assert.Equal(existingId, found!.Id);
        Assert.Null(notFound);
    }

    [Fact(DisplayName = "UTC_WQQ03 (N) - GetWaterQualityAnalyticsHandler -> Trả về chỉ số tuân thủ và xu hướng chất lượng nước")]
    public async Task UTC_WQQ03_GetWaterQualityAnalytics_ReturnsAnalyticsResponse()
    {
        var query = new GetWaterQualityAnalyticsQuery
        {
            FromDate = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc),
            ToDate = new DateTime(2026, 11, 27, 0, 0, 0, DateTimeKind.Utc)
        };
        var expected = new WaterQualityAnalyticsResponse
        {
            TotalLogs = 20,
            WithinLimitsCount = 18,
            WarningCount = 2,
            DangerCount = 0,
            ComplianceRatePercentage = 90.0,
            AvgPh = 7.42m,
            AvgChlorine = 1.75m
        };

        _operationsMock
            .Setup(o => o.GetWaterQualityAnalyticsAsync(query, It.IsAny<CancellationToken>()))
            .ReturnsAsync(expected);

        var handler = new GetWaterQualityAnalyticsHandler(_operationsMock.Object);
        var result = await handler.Handle(query, CancellationToken.None);

        Assert.Equal(20, result.TotalLogs);
        Assert.Equal(90.0, result.ComplianceRatePercentage);
        Assert.Equal(7.42m, result.AvgPh);
    }

    [Fact(DisplayName = "UTC_WQQ04 (N) - GetPoolDutyOptionsHandler -> Trả về danh sách nhân viên cứu hộ và ca trực")]
    public async Task UTC_WQQ04_GetPoolDutyOptions_ReturnsStaffsAndShifts()
    {
        var expected = new PoolDutyOptionsResponse
        {
            Staffs = [new PoolDutyStaffOptionDto { EmployeeId = Guid.NewGuid(), FullName = "Trần Văn C", RoleName = "LIFEGUARD" }],
            Shifts = [new PoolDutyShiftOptionDto { ShiftId = Guid.NewGuid(), Name = "Ca sáng", StartTime = new TimeOnly(6, 0), EndTime = new TimeOnly(11, 30) }]
        };

        _operationsMock.Setup(o => o.GetPoolDutyOptionsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(expected);

        var handler = new GetPoolDutyOptionsHandler(_operationsMock.Object);
        var result = await handler.Handle(new GetPoolDutyOptionsQuery(), CancellationToken.None);

        Assert.Single(result.Staffs);
        Assert.Single(result.Shifts);
    }
}
