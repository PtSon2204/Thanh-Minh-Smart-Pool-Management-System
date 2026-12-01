using MediatR;
using Microsoft.Extensions.Caching.Memory;
using Moq;
using SmartPool.Application.Features.AccessControlPool.Helpers;
using SmartPool.Application.Features.ManageTickets.Ticket.Commands.CheckoutOnline;
using SmartPool.Application.Features.ManageTickets.Ticket.Commands.CreatePendingOrder;
using SmartPool.Application.Features.ManageTickets.Ticket.Commands.SellOfflineTicket;
using SmartPool.Application.Features.ManageTickets.Ticket.DTOs;
using SmartPool.Application.Interfaces.Repositories;
using SmartPool.Domain.Entities;

namespace SmartPool.UnitTests.Features.AccessControl;

public sealed class PoolMaintenanceLockTests
{
    private static Mock<IPoolOperationalConfigOperations> MaintenanceConfig(string? reason = "Nước mức nguy hiểm")
    {
        var mock = new Mock<IPoolOperationalConfigOperations>();
        mock.Setup(x => x.GetAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PoolOperationalConfig
            {
                OperationalStatus = "Maintenance",
                StatusReason = reason,
                IsAutoSuspended = true
            });
        return mock;
    }

    [Fact]
    public async Task Guard_AllowsNullOrOperatingPool()
    {
        await PoolMaintenanceGuard.EnsureOperatingAsync(null, "Blocked", CancellationToken.None);

        var operatingMock = new Mock<IPoolOperationalConfigOperations>();
        operatingMock.Setup(x => x.GetAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PoolOperationalConfig { OperationalStatus = "Operating" });

        await PoolMaintenanceGuard.EnsureOperatingAsync(operatingMock.Object, "Blocked", CancellationToken.None);
    }

    [Fact]
    public async Task Guard_ThrowsDefaultReasonWhenMaintenanceReasonIsBlank()
    {
        var maintenanceMock = MaintenanceConfig("   ");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            PoolMaintenanceGuard.EnsureOperatingAsync(maintenanceMock.Object, "Tạm ngưng đặt vé.", CancellationToken.None));

        Assert.Contains(PoolMaintenanceGuard.DefaultMaintenanceReason, error.Message);
        Assert.Contains("Tạm ngưng đặt vé.", error.Message);
    }

    [Fact]
    public async Task CheckoutOnlineHandler_WhenPoolInMaintenance_ThrowsBeforeReadingTicketsOrSavingOrder()
    {
        var ticketTypes = new Mock<ITicketTypeOperations>();
        var ticketOrders = new Mock<ITicketOrderOperations>();
        var vouchers = new Mock<IVoucherOperations>();
        var users = new Mock<IUserOperations>();
        var sender = new Mock<ISender>();
        var configOps = MaintenanceConfig("Xử lý Clo dư");

        var handler = new CheckoutOnlineHandler(
            ticketTypes.Object,
            ticketOrders.Object,
            vouchers.Object,
            users.Object,
            TimeProvider.System,
            sender.Object,
            configOps.Object);

        var command = new CheckoutOnlineCommand
        {
            UserId = Guid.NewGuid(),
            Items = [new CheckoutItemDto { TicketTypeId = Guid.NewGuid(), Quantity = 1 }]
        };

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => handler.Handle(command, CancellationToken.None));

        Assert.Contains("Xử lý Clo dư", error.Message);
        Assert.Contains("Tạm ngưng đặt vé online.", error.Message);
        ticketTypes.Verify(x => x.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        ticketOrders.Verify(x => x.CreateOrderAsync(It.IsAny<Order>(), It.IsAny<IEnumerable<OrderDetail>>(), It.IsAny<Payment>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SellOfflineTicketHandler_WhenPoolInMaintenance_ThrowsBeforeCreatingOrder()
    {
        var ticketOrders = new Mock<ITicketOrderOperations>();
        var ticketTypes = new Mock<ITicketTypeOperations>();
        var users = new Mock<IUserOperations>();
        var vouchers = new Mock<IVoucherOperations>();
        var configOps = MaintenanceConfig("Bảo trì hệ thống lọc");

        var handler = new SellOfflineTicketHandler(
            ticketOrders.Object,
            ticketTypes.Object,
            users.Object,
            vouchers.Object,
            TimeProvider.System,
            poolConfigOperations: configOps.Object);

        var command = new SellOfflineTicketCommand
        {
            Items = [new SellOfflineTicketItem { TicketTypeId = Guid.NewGuid(), Quantity = 1 }]
        };

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => handler.Handle(command, CancellationToken.None));

        Assert.Contains("Bảo trì hệ thống lọc", error.Message);
        Assert.Contains("Tạm ngưng bán vé tại quầy.", error.Message);
        ticketTypes.Verify(x => x.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        ticketOrders.Verify(x => x.CreateOfflineSaleAsync(It.IsAny<Order>(), It.IsAny<IEnumerable<OrderDetail>>(), It.IsAny<Payment>(), It.IsAny<IEnumerable<Ticket>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task CreatePendingOrderHandler_WhenPoolInMaintenance_ThrowsBeforeCreatingPendingOrder()
    {
        var ticketTypes = new Mock<ITicketTypeOperations>();
        var ticketOrders = new Mock<ITicketOrderOperations>();
        var users = new Mock<IUserOperations>();
        var vouchers = new Mock<IVoucherOperations>();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var configOps = MaintenanceConfig("Nước mức nguy hiểm");

        var handler = new CreatePendingOrderHandler(
            ticketTypes.Object,
            ticketOrders.Object,
            users.Object,
            vouchers.Object,
            cache,
            TimeProvider.System,
            configOps.Object);

        var command = new CreatePendingOrderCommand
        {
            Items = [new SellOfflineTicketItem { TicketTypeId = Guid.NewGuid(), Quantity = 1 }]
        };

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => handler.Handle(command, CancellationToken.None));

        Assert.Contains("Nước mức nguy hiểm", error.Message);
        Assert.Contains("Tạm ngưng tạo đơn bán vé tại quầy.", error.Message);
        ticketTypes.Verify(x => x.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        ticketOrders.Verify(x => x.CreateOrderAsync(It.IsAny<Order>(), It.IsAny<IEnumerable<OrderDetail>>(), It.IsAny<Payment>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
