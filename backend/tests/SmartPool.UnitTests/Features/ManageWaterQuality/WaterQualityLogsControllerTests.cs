using System.Security.Claims;
using FluentValidation;
using FluentValidation.Results;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using SmartPool.API.Controllers;
using SmartPool.Application.Common.Models;
using SmartPool.Application.Features.ManageWaterQuality.Commands.CreateWaterQualityLog;
using SmartPool.Application.Features.ManageWaterQuality.Commands.TrendPoolDuty;
using SmartPool.Application.Features.ManageWaterQuality.Dtos;
using SmartPool.Application.Features.ManageWaterQuality.Queries.GetPoolDutyOptions;
using SmartPool.Application.Features.ManageWaterQuality.Queries.GetPoolDutySchedules;
using SmartPool.Application.Features.ManageWaterQuality.Queries.GetTodayWaterQualityGate;
using SmartPool.Application.Features.ManageWaterQuality.Queries.GetWaterQualityAnalytics;
using SmartPool.Application.Features.ManageWaterQuality.Queries.GetWaterQualityLogById;
using SmartPool.Application.Features.ManageWaterQuality.Queries.GetWaterQualityLogs;
using SmartPool.Application.Features.ManageWaterQuality.Queries.PreviewWaterQualityEvaluation;
using SmartPool.Application.Features.ManageWaterQuality.Services;
using Xunit;

namespace SmartPool.UnitTests.Features.ManageWaterQuality;

public sealed class WaterQualityLogsControllerTests
{
    private readonly Mock<ISender> _senderMock = new();

    private WaterQualityLogsController CreateController(Guid? actorId = null)
    {
        var controller = new WaterQualityLogsController(_senderMock.Object);
        var identity = actorId.HasValue
            ? new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, actorId.Value.ToString())], "TestAuth")
            : new ClaimsIdentity();

        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(identity)
            }
        };
        return controller;
    }

    [Fact(DisplayName = "UTC_WQC01 (N) - Các endpoint truy vấn (GetLogs, GetAnalytics, GetTodayDutyGate, GetDutySchedules, Options) trả về 200 OK")]
    public async Task UTC_WQC01_QueryEndpoints_ReturnOk()
    {
        var logsQuery = new GetWaterQualityLogsQuery();
        _senderMock.Setup(s => s.Send(logsQuery, It.IsAny<CancellationToken>())).ReturnsAsync(new PagedResponse<WaterQualityLogDto>());

        var analyticsQuery = new GetWaterQualityAnalyticsQuery();
        _senderMock.Setup(s => s.Send(analyticsQuery, It.IsAny<CancellationToken>())).ReturnsAsync(new WaterQualityAnalyticsResponse { TotalLogs = 5 });

        _senderMock.Setup(s => s.Send(It.IsAny<GetTodayWaterQualityGateQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TodayWaterQualityGateDto(false, null, null, null));

        var schedulesQuery = new GetPoolDutySchedulesQuery();
        _senderMock.Setup(s => s.Send(schedulesQuery, It.IsAny<CancellationToken>())).ReturnsAsync(new PagedResponse<PoolDutyScheduleDto>());

        _senderMock.Setup(s => s.Send(It.IsAny<GetPoolDutyOptionsQuery>(), It.IsAny<CancellationToken>())).ReturnsAsync(new PoolDutyOptionsResponse());

        var controller = CreateController();

        Assert.IsType<OkObjectResult>(await controller.GetLogs(logsQuery, CancellationToken.None));
        Assert.IsType<OkObjectResult>(await controller.GetAnalytics(analyticsQuery, CancellationToken.None));
        Assert.IsType<OkObjectResult>(await controller.GetTodayDutyGate(CancellationToken.None));
        Assert.IsType<OkObjectResult>(await controller.GetDutySchedules(schedulesQuery, CancellationToken.None));
        Assert.IsType<OkObjectResult>(await controller.GetDutyScheduleOptions(CancellationToken.None));
    }

    [Fact(DisplayName = "UTC_WQC02 (N/A) - GetById trả về 200 OK khi tìm thấy phiếu và 404 NotFound khi không tồn tại")]
    public async Task UTC_WQC02_GetById_ReturnsOkOrNotFound()
    {
        var foundId = Guid.NewGuid();
        var missingId = Guid.NewGuid();

        _senderMock.Setup(s => s.Send(It.Is<GetWaterQualityLogByIdQuery>(q => q.Id == foundId), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new WaterQualityLogDto { Id = foundId });
        _senderMock.Setup(s => s.Send(It.Is<GetWaterQualityLogByIdQuery>(q => q.Id == missingId), It.IsAny<CancellationToken>()))
            .ReturnsAsync((WaterQualityLogDto?)null);

        var controller = CreateController();

        Assert.IsType<OkObjectResult>(await controller.GetById(foundId, CancellationToken.None));
        Assert.IsType<NotFoundObjectResult>(await controller.GetById(missingId, CancellationToken.None));
    }

    [Fact(DisplayName = "UTC_WQC03 (N/E) - PreviewEvaluation trả về 200 OK khi hợp lệ và 400 BadRequest khi ValidationException")]
    public async Task UTC_WQC03_PreviewEvaluation_ReturnsOkOrBadRequest()
    {
        var validQuery = new PreviewWaterQualityEvaluationQuery { PhValue = 7.4m, FreeChlorineMgL = 1.8m };
        var invalidQuery = new PreviewWaterQualityEvaluationQuery { PhValue = 16m, FreeChlorineMgL = 1.8m };

        _senderMock.Setup(s => s.Send(validQuery, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new WaterQualityEvaluationResult { Status = WaterQualityConstants.StatusWithinLimits });
        _senderMock.Setup(s => s.Send(invalidQuery, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ValidationException([new ValidationFailure("PhValue", "pH không hợp lệ")]));

        var controller = CreateController();

        Assert.IsType<OkObjectResult>(await controller.PreviewEvaluation(validQuery, CancellationToken.None));
        Assert.IsType<BadRequestObjectResult>(await controller.PreviewEvaluation(invalidQuery, CancellationToken.None));
    }

    [Fact(DisplayName = "UTC_WQC04 (N/E) - CreateLog ánh xạ đúng 201 Created, 400 BadRequest, 401 Unauthorized, 404 NotFound và 409 Conflict")]
    public async Task UTC_WQC04_CreateLog_MapsStatusCodesProperly()
    {
        var okCmd = new CreateWaterQualityLogCommand { PhValue = 7.4m, FreeChlorineMgL = 1.8m };
        var invalidCmd = new CreateWaterQualityLogCommand { PhValue = -1m };
        var unauthCmd = new CreateWaterQualityLogCommand { PhValue = 7.2m };
        var notFoundCmd = new CreateWaterQualityLogCommand { PhValue = 7.3m };
        var conflictCmd = new CreateWaterQualityLogCommand { PhValue = 7.5m };

        _senderMock.Setup(s => s.Send(okCmd, It.IsAny<CancellationToken>())).ReturnsAsync(new WaterQualityLogDto { Status = WaterQualityConstants.StatusWithinLimits });
        _senderMock.Setup(s => s.Send(invalidCmd, It.IsAny<CancellationToken>())).ThrowsAsync(new ValidationException([new ValidationFailure("PhValue", "Invalid")]));
        _senderMock.Setup(s => s.Send(unauthCmd, It.IsAny<CancellationToken>())).ThrowsAsync(new UnauthorizedAccessException("Forbidden role"));
        _senderMock.Setup(s => s.Send(notFoundCmd, It.IsAny<CancellationToken>())).ThrowsAsync(new KeyNotFoundException("Task not found"));
        _senderMock.Setup(s => s.Send(conflictCmd, It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("Revision conflict"));

        var controller = CreateController();

        var created = Assert.IsType<ObjectResult>(await controller.CreateLog(okCmd, CancellationToken.None));
        Assert.Equal(StatusCodes.Status201Created, created.StatusCode);

        Assert.IsType<BadRequestObjectResult>(await controller.CreateLog(invalidCmd, CancellationToken.None));
        Assert.IsType<UnauthorizedObjectResult>(await controller.CreateLog(unauthCmd, CancellationToken.None));
        Assert.IsType<NotFoundObjectResult>(await controller.CreateLog(notFoundCmd, CancellationToken.None));
        Assert.IsType<ConflictObjectResult>(await controller.CreateLog(conflictCmd, CancellationToken.None));
    }

    [Fact(DisplayName = "UTC_WQC05 (N/E) - AssignTrendDutySchedule và CompleteTrendDutySchedule kiểm tra claim 401 và lỗi 403/404")]
    public async Task UTC_WQC05_TrendDutyEndpoints_CheckActorClaimAndMapExceptions()
    {
        var scheduleId = Guid.NewGuid();
        var employeeId = Guid.NewGuid();
        var actorId = Guid.NewGuid();

        // Không có claim -> 401
        var unauthController = CreateController(actorId: null);
        Assert.IsType<UnauthorizedResult>(await unauthController.AssignTrendDutySchedule(
            scheduleId, new WaterQualityLogsController.AssignTrendDutyRequest(employeeId, null), CancellationToken.None));
        Assert.IsType<UnauthorizedResult>(await unauthController.CompleteTrendDutySchedule(
            scheduleId, new WaterQualityLogsController.CompleteTrendDutyRequest(null), CancellationToken.None));

        // Có claim hợp lệ
        _senderMock.Setup(s => s.Send(It.Is<AssignTrendPoolDutyCommand>(c => c.ScheduleId == scheduleId && c.ActorId == actorId), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PoolDutyScheduleDto { Id = scheduleId, AssignedEmployeeId = employeeId });

        _senderMock.Setup(s => s.Send(It.Is<CompleteTrendPoolDutyCommand>(c => c.ScheduleId == scheduleId && c.ActorId == actorId), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new UnauthorizedAccessException("Không phải ca trực được giao"));

        var authController = CreateController(actorId);
        Assert.IsType<OkObjectResult>(await authController.AssignTrendDutySchedule(
            scheduleId, new WaterQualityLogsController.AssignTrendDutyRequest(employeeId, null), CancellationToken.None));

        var forbidden = Assert.IsType<ObjectResult>(await authController.CompleteTrendDutySchedule(
            scheduleId, new WaterQualityLogsController.CompleteTrendDutyRequest(null), CancellationToken.None));
        Assert.Equal(StatusCodes.Status403Forbidden, forbidden.StatusCode);

        var futureScheduleId = Guid.NewGuid();
        _senderMock.Setup(s => s.Send(It.Is<CompleteTrendPoolDutyCommand>(c => c.ScheduleId == futureScheduleId && c.ActorId == actorId), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Chưa đến ngày thực hiện lịch trực bể (01/12/2026)."));

        Assert.IsType<BadRequestObjectResult>(await authController.CompleteTrendDutySchedule(
            futureScheduleId, new WaterQualityLogsController.CompleteTrendDutyRequest(null), CancellationToken.None));
    }
}
