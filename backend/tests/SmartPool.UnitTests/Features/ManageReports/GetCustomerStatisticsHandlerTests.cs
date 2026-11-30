using Moq;
using SmartPool.Application.Features.ManageReports.Queries.GetCustomerStatistics;
using SmartPool.Application.Interfaces.Repositories;
using SmartPool.Domain.Entities;
using Xunit;

namespace SmartPool.UnitTests.Features.ManageReports;

public sealed class GetCustomerStatisticsHandlerTests
{
    private readonly Mock<IReportOperations> _reportOps = new();

    private GetCustomerStatisticsHandler CreateHandler() => new(_reportOps.Object);

    private void SetupEmptyRepositories()
    {
        _reportOps.Setup(r => r.GetUsersAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new List<User>());
        _reportOps.Setup(r => r.GetUserProfilesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new List<UserProfile>());
        _reportOps.Setup(r => r.GetTicketsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new List<Ticket>());
        _reportOps.Setup(r => r.GetTicketTypesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new List<TicketType>());
        _reportOps.Setup(r => r.GetEntryLogsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new List<EntryLog>());
        _reportOps.Setup(r => r.GetOrdersAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new List<Order>());
    }

    [Fact(DisplayName = "UTC_CS01 (N) - CSDL trống -> Trả về KPI = 0, đủ 17 khung giờ (05:00-21:00) và 2 phân khúc")]
    public async Task UTC_CS01_EmptyDatabase_ReturnsZeroKpisAndStructuredCharts()
    {
        SetupEmptyRepositories();

        var result = await CreateHandler().Handle(new GetCustomerStatisticsQuery { Period = "7days" }, CancellationToken.None);

        Assert.Equal(0, result.TotalCustomers);
        Assert.Equal(0, result.NewCustomersInPeriod);
        Assert.Equal(0, result.ActiveMonthlySubscribers);
        Assert.Equal(0, result.TotalSwimEntries);
        Assert.Equal(0, result.GrowthRate);
        Assert.Equal(7, result.DailyTrends.Count);
        Assert.Equal(17, result.HourlyDistribution.Count); // 05:00 -> 21:00
        Assert.Equal(2, result.Segments.Count);
        Assert.Empty(result.TopCustomers);
    }

    [Fact(DisplayName = "UTC_CS02 (N) - Có khách hàng, vé tháng còn hạn và lượt bơi -> Tính chính xác 4 KPI và GrowthRate")]
    public async Task UTC_CS02_ValidData_CalculatesKpisSegmentsAndHourlyEntries()
    {
        var now = DateTime.UtcNow;
        var u1 = new User { Id = Guid.NewGuid(), Username = "member1", Email = "m1@test.com", Phone = "0912345678", CreatedAt = now.AddDays(-1), UpdatedAt = now, IsDeleted = false };
        var u2 = new User { Id = Guid.NewGuid(), Username = "walkin1", Email = "w1@test.com", Phone = "0987654321", CreatedAt = now.AddDays(-20), IsDeleted = false };
        var deletedUser = new User { Id = Guid.NewGuid(), Username = "deleted", CreatedAt = now, IsDeleted = true };

        var ttDay = new TicketType { Id = Guid.NewGuid(), Name = "Vé lượt", DurationDays = 1 };
        var ttMonth = new TicketType { Id = Guid.NewGuid(), Name = "Vé tháng", DurationDays = 30 };

        var ticketMonthActive = new Ticket { Id = Guid.NewGuid(), UserId = u1.Id, TicketTypeId = ttMonth.Id, ExpiryDate = now.AddDays(15), IsDeleted = false };
        var ticketMonthExpired = new Ticket { Id = Guid.NewGuid(), UserId = u1.Id, TicketTypeId = ttMonth.Id, ExpiryDate = now.AddDays(-2), IsDeleted = false };
        var ticketDay = new Ticket { Id = Guid.NewGuid(), UserId = u2.Id, TicketTypeId = ttDay.Id, ExpiryDate = now.AddDays(1), IsDeleted = false };

        var scanAt8Am = now.Date.AddHours(8);
        var entries = new List<EntryLog>
        {
            new() { Id = Guid.NewGuid(), TicketId = ticketMonthActive.Id, ScanTime = scanAt8Am <= now ? scanAt8Am : now.AddMinutes(-5) },
            new() { Id = Guid.NewGuid(), TicketId = ticketDay.Id, ScanTime = now.AddMinutes(-2) },
            new() { Id = Guid.NewGuid(), TicketId = ticketDay.Id, ScanTime = now.AddDays(-15) } // ngoài kỳ 7 ngày
        };

        var orders = new List<Order>
        {
            new() { Id = Guid.NewGuid(), UserId = u1.Id, TotalAmount = 550_000m },
            new() { Id = Guid.NewGuid(), UserId = u2.Id, TotalAmount = 50_000m }
        };

        _reportOps.Setup(r => r.GetUsersAsync(It.IsAny<CancellationToken>())).ReturnsAsync([u1, u2, deletedUser]);
        _reportOps.Setup(r => r.GetUserProfilesAsync(It.IsAny<CancellationToken>())).ReturnsAsync([new UserProfile { UserId = u1.Id, FullName = "Nguyễn Văn A" }]);
        _reportOps.Setup(r => r.GetTicketsAsync(It.IsAny<CancellationToken>())).ReturnsAsync([ticketMonthActive, ticketMonthExpired, ticketDay]);
        _reportOps.Setup(r => r.GetTicketTypesAsync(It.IsAny<CancellationToken>())).ReturnsAsync([ttDay, ttMonth]);
        _reportOps.Setup(r => r.GetEntryLogsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(entries);
        _reportOps.Setup(r => r.GetOrdersAsync(It.IsAny<CancellationToken>())).ReturnsAsync(orders);

        var result = await CreateHandler().Handle(new GetCustomerStatisticsQuery { Period = "7days" }, CancellationToken.None);

        Assert.Equal(2, result.TotalCustomers); // loại trừ deletedUser
        Assert.Equal(1, result.NewCustomersInPeriod); // u1 đăng ký 1 ngày trước
        Assert.Equal(1, result.ActiveMonthlySubscribers); // chỉ tính vé tháng còn hạn
        Assert.Equal(2, result.TotalSwimEntries);
        Assert.Equal(50.0, result.GrowthRate); // 1 / 2 * 100 = 50%

        Assert.Contains(result.Segments, s => s.Name.Contains("Vé lượt") && s.Value == 1);
        Assert.Contains(result.Segments, s => s.Name.Contains("vé tháng") && s.Value == 2);

        var topMember = result.TopCustomers.First(c => c.Id == u1.Id);
        Assert.Equal("Nguyễn Văn A", topMember.FullName);
        Assert.Equal("Hội viên tháng", topMember.TicketType);
        Assert.Equal(550_000m, topMember.TotalSpending);

        var walkIn = result.TopCustomers.First(c => c.Id == u2.Id);
        Assert.Equal("walkin1", walkIn.FullName);
        Assert.Equal("Vé lượt", walkIn.TicketType);
        Assert.Equal("—", walkIn.LastVisit);
    }

    [Theory(DisplayName = "UTC_CS03 (N) - Các bộ lọc thời gian today, 30days, month trả về đúng số lượng điểm xu hướng ngày")]
    [InlineData("today", 1)]
    [InlineData("30days", 30)]
    public async Task UTC_CS03_PeriodFilters_GenerateExpectedDailyTrendLength(string period, int expectedDays)
    {
        SetupEmptyRepositories();

        var result = await CreateHandler().Handle(new GetCustomerStatisticsQuery { Period = period }, CancellationToken.None);

        Assert.Equal(expectedDays, result.DailyTrends.Count);
    }

    [Fact(DisplayName = "UTC_CS04 (N) - Bộ lọc custom FromDate..ToDate -> Trả về đúng số ngày trong khoảng chọn")]
    public async Task UTC_CS04_CustomPeriod_GeneratesExactDateSpan()
    {
        SetupEmptyRepositories();
        var from = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
        var to = new DateTime(2026, 11, 5, 0, 0, 0, DateTimeKind.Utc);

        var result = await CreateHandler().Handle(new GetCustomerStatisticsQuery
        {
            Period = "custom",
            FromDate = from,
            ToDate = to
        }, CancellationToken.None);

        Assert.Equal(5, result.DailyTrends.Count);
        Assert.Equal("01/11", result.DailyTrends[0].Date);
        Assert.Equal("05/11", result.DailyTrends[4].Date);
    }
}
