using Moq;
using SmartPool.Application.Features.AccessControlPool.Commands.TogglePoolMaintenance;
using SmartPool.Application.Features.AccessControlPool.Commands.UpdatePoolOperationalConfig;
using SmartPool.Application.Features.AccessControlPool.Contracts;
using SmartPool.Application.Features.AccessControlPool.Queries.GetPoolLiveStatus;
using SmartPool.Application.Interfaces.Repositories;
using SmartPool.Domain.Entities;
using SmartPool.Infrastructure.Persistence.Repositories.Tickets;

namespace SmartPool.UnitTests.Features.AccessControl;

public sealed class PoolOperationalHandlersTests
{
    [Fact]
    public async Task GetPoolLiveStatusHandler_ForwardsToOperations()
    {
        var expected = new PoolLiveStatusResponse(
            Guid.NewGuid(),
            "Bể bơi Thành Minh",
            100,
            80,
            "06:00",
            "11:30",
            "13:30",
            "19:30",
            "Operating",
            "Operating",
            null,
            false,
            DateTime.UtcNow,
            "Admin",
            5,
            3,
            8,
            8.0,
            false,
            true,
            "Ca sáng (06:00 - 11:30)");
        var operations = new Mock<IPoolAccessOperations>();
        operations.Setup(o => o.GetLiveStatusAsync(It.IsAny<CancellationToken>())).ReturnsAsync(expected);

        var handler = new GetPoolLiveStatusHandler(operations.Object);
        var result = await handler.Handle(new GetPoolLiveStatusQuery(), CancellationToken.None);

        Assert.Same(expected, result);
        operations.Verify(o => o.GetLiveStatusAsync(CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task UpdatePoolOperationalConfigHandler_ForwardsCommandToOperations()
    {
        var command = new UpdatePoolOperationalConfigCommand(120, 85, "05:30", "11:30", "14:00", "20:00")
        {
            AdminName = "admin01"
        };
        var expected = new PoolOperationalConfigActionResponse("OK", new PoolOperationalConfig { MaxCapacity = 120 });
        var operations = new Mock<IPoolAccessOperations>();
        operations.Setup(o => o.UpdateOperationalConfigAsync(command, It.IsAny<CancellationToken>())).ReturnsAsync(expected);

        var handler = new UpdatePoolOperationalConfigHandler(operations.Object);
        var result = await handler.Handle(command, CancellationToken.None);

        Assert.Same(expected, result);
        operations.Verify(o => o.UpdateOperationalConfigAsync(command, CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task TogglePoolMaintenanceHandler_ForwardsStatusReasonAndAdminName()
    {
        var command = new TogglePoolMaintenanceCommand("Maintenance", "Hỏng máy bơm")
        {
            AdminName = "admin01"
        };
        var expected = new PoolOperationalConfigActionResponse("OK", new PoolOperationalConfig { OperationalStatus = "Maintenance" });
        var operations = new Mock<IPoolAccessOperations>();
        operations.Setup(o => o.ToggleMaintenanceAsync("Maintenance", "Hỏng máy bơm", "admin01", It.IsAny<CancellationToken>()))
            .ReturnsAsync(expected);

        var handler = new TogglePoolMaintenanceHandler(operations.Object);
        var result = await handler.Handle(command, CancellationToken.None);

        Assert.Same(expected, result);
        operations.Verify(o => o.ToggleMaintenanceAsync("Maintenance", "Hỏng máy bơm", "admin01", CancellationToken.None), Times.Once);
    }

    [Theory]
    [InlineData(5, 59, false, 0, 0, 0, 0)]
    [InlineData(6, 0, true, 23, 0, 4, 30)]
    [InlineData(11, 30, true, 23, 0, 4, 30)]
    [InlineData(12, 0, false, 0, 0, 0, 0)]
    [InlineData(13, 30, true, 6, 30, 12, 30)]
    [InlineData(19, 30, true, 6, 30, 12, 30)]
    [InlineData(19, 31, false, 0, 0, 0, 0)]
    public void GetActiveShiftBounds_ReturnsOnlyCurrentShiftWindowInUtc(
        int hour, int minute, bool hasShift,
        int expectedStartHourUtc, int expectedStartMinuteUtc,
        int expectedEndHourUtc, int expectedEndMinuteUtc)
    {
        var config = new PoolOperationalConfig
        {
            MorningStartTime = new TimeOnly(6, 0),
            MorningEndTime = new TimeOnly(11, 30),
            AfternoonStartTime = new TimeOnly(13, 30),
            AfternoonEndTime = new TimeOnly(19, 30),
        };
        var date = new DateOnly(2026, 10, 5);

        var bounds = PoolAccessOperations.GetActiveShiftBounds(config, date, new TimeOnly(hour, minute));

        if (!hasShift)
        {
            Assert.Null(bounds);
            return;
        }

        Assert.NotNull(bounds);
        Assert.Equal(expectedStartHourUtc, bounds.Value.StartUtc.Hour);
        Assert.Equal(expectedStartMinuteUtc, bounds.Value.StartUtc.Minute);
        Assert.Equal(expectedEndHourUtc, bounds.Value.EndUtc.Hour);
        Assert.Equal(expectedEndMinuteUtc, bounds.Value.EndUtc.Minute);
    }
}
