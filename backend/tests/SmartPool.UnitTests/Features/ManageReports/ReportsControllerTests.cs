using MediatR;
using Microsoft.AspNetCore.Mvc;
using Moq;
using SmartPool.API.Controllers;
using SmartPool.Application.Features.ManageReports.Queries.GetCustomerStatistics;
using SmartPool.Application.Features.ManageReports.Queries.GetIncidentStatistics;
using SmartPool.Application.Features.ManageReports.Queries.GetMonthlyTicketStatistics;
using SmartPool.Application.Features.ManageReports.Queries.GetRentalStatistics;
using SmartPool.Application.Features.ManageReports.Queries.GetRevenueStatistics;
using SmartPool.Application.Features.ManageReports.Queries.GetTicketRevenueStatistics;
using Xunit;

namespace SmartPool.UnitTests.Features.ManageReports;

public sealed class ReportsControllerTests
{
    private readonly Mock<ISender> _senderMock = new();

    private ReportsController CreateController() => new(_senderMock.Object);

    [Fact(DisplayName = "UTC_RC01 (N) - GetCustomerStatistics gửi đúng query qua MediatR và trả về 200 OK")]
    public async Task UTC_RC01_GetCustomerStatistics_ReturnsOk()
    {
        var query = new GetCustomerStatisticsQuery { Period = "7days" };
        var expected = new CustomerStatisticsResponse { TotalCustomers = 120 };
        _senderMock.Setup(s => s.Send(query, It.IsAny<CancellationToken>())).ReturnsAsync(expected);

        var result = await CreateController().GetCustomerStatistics(query, CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Same(expected, ok.Value);
    }

    [Fact(DisplayName = "UTC_RC02 (N) - GetTicketRevenueStatistics gửi đúng query qua MediatR và trả về 200 OK")]
    public async Task UTC_RC02_GetTicketRevenueStatistics_ReturnsOk()
    {
        var query = new GetTicketRevenueStatisticsQuery { Period = "30days", TicketCategory = "VE_LUOT" };
        var expected = new TicketRevenueStatisticsResponse { TotalTicketsSold = 45, TotalRevenue = 2_250_000m };
        _senderMock.Setup(s => s.Send(query, It.IsAny<CancellationToken>())).ReturnsAsync(expected);

        var result = await CreateController().GetTicketRevenueStatistics(query, CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Same(expected, ok.Value);
    }

    [Fact(DisplayName = "UTC_RC03 (N) - GetMonthlyTicketStatistics gửi đúng query qua MediatR và trả về 200 OK")]
    public async Task UTC_RC03_GetMonthlyTicketStatistics_ReturnsOk()
    {
        var query = new GetMonthlyTicketStatisticsQuery { Filter = "expiring_soon" };
        var expected = new MonthlyTicketStatisticsResponse { ActiveTickets = 32, ExpiringSoonTickets = 4 };
        _senderMock.Setup(s => s.Send(query, It.IsAny<CancellationToken>())).ReturnsAsync(expected);

        var result = await CreateController().GetMonthlyTicketStatistics(query, CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Same(expected, ok.Value);
    }

    [Fact(DisplayName = "UTC_RC04 (N) - GetIncidentStatistics gửi đúng query qua MediatR và trả về 200 OK")]
    public async Task UTC_RC04_GetIncidentStatistics_ReturnsOk()
    {
        var query = new GetIncidentStatisticsQuery { Filter = "all" };
        var expected = new IncidentStatisticsResponse { TotalIncidents = 14, ResolvedIncidents = 13 };
        _senderMock.Setup(s => s.Send(query, It.IsAny<CancellationToken>())).ReturnsAsync(expected);

        var result = await CreateController().GetIncidentStatistics(query, CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Same(expected, ok.Value);
    }

    [Fact(DisplayName = "UTC_RC05 (N) - GetRevenueStatistics gửi đúng query qua MediatR và trả về 200 OK")]
    public async Task UTC_RC05_GetRevenueStatistics_ReturnsOk()
    {
        var query = new GetRevenueStatisticsQuery { Period = "month" };
        var expected = new RevenueStatisticsResponse { TotalRevenue = 45_600_000m };
        _senderMock.Setup(s => s.Send(query, It.IsAny<CancellationToken>())).ReturnsAsync(expected);

        var result = await CreateController().GetRevenueStatistics(query, CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Same(expected, ok.Value);
    }

    [Fact(DisplayName = "UTC_RC06 (N) - GetRentalStatistics gửi đúng query qua MediatR và trả về 200 OK")]
    public async Task UTC_RC06_GetRentalStatistics_ReturnsOk()
    {
        var query = new GetRentalStatisticsQuery { Period = "7days" };
        var expected = new RentalStatisticsResponse { TotalRentals = 28, TotalFee = 840_000m };
        _senderMock.Setup(s => s.Send(query, It.IsAny<CancellationToken>())).ReturnsAsync(expected);

        var result = await CreateController().GetRentalStatistics(query, CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Same(expected, ok.Value);
    }
}
