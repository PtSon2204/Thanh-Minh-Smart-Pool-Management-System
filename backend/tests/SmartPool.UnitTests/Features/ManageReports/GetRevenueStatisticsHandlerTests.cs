using Moq;
using SmartPool.Application.Features.ManageReports.Queries.GetRevenueStatistics;
using SmartPool.Application.Interfaces.Repositories;
using SmartPool.Domain.Entities;
using Xunit;

namespace SmartPool.UnitTests.Features.ManageReports;

public sealed class GetRevenueStatisticsHandlerTests
{
    private readonly Mock<IReportOperations> _reportOps = new();

    private GetRevenueStatisticsHandler CreateHandler() => new(_reportOps.Object);

    private void SetupEmptyRepositories()
    {
        _reportOps.Setup(r => r.GetOrdersAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new List<Order>());
        _reportOps.Setup(r => r.GetOrderDetailsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new List<OrderDetail>());
        _reportOps.Setup(r => r.GetTicketTypesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new List<TicketType>());
        _reportOps.Setup(r => r.GetRentalsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new List<Rental>());
        _reportOps.Setup(r => r.GetRentalTransactionsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new List<RentalTransaction>());
        _reportOps.Setup(r => r.GetProductsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new List<Product>());
    }

    [Fact(DisplayName = "UTC_RV01 (N) - Không có phát sinh giao dịch -> Doanh thu = 0 và tăng trưởng = 0%")]
    public async Task UTC_RV01_EmptyDatabase_ReturnsZeroRevenue()
    {
        SetupEmptyRepositories();

        var result = await CreateHandler().Handle(new GetRevenueStatisticsQuery { Period = "7days" }, CancellationToken.None);

        Assert.Equal(0m, result.TotalRevenue);
        Assert.Equal(0m, result.TicketRevenue);
        Assert.Equal(0m, result.RentalRevenue);
        Assert.Equal(0, result.TotalTransactions);
        Assert.Equal(0.0, result.RevenueGrowthRate);
        Assert.Equal(2, result.RevenueBySource.Count);
        Assert.Empty(result.TopItems);
    }

    [Fact(DisplayName = "UTC_RV02 (N) - Tổng hợp doanh thu từ Bán vé + Phí thuê đồ + Tiền khấu trừ cọc (RetainedAmount)")]
    public async Task UTC_RV02_CombinedSources_AggregatesTicketAndRentalRevenueAccurately()
    {
        var now = DateTime.UtcNow;
        var ttAdult = new TicketType { Id = Guid.NewGuid(), Name = "Vé tháng người lớn" };
        var productGoggles = new Product { Id = Guid.NewGuid(), Name = "Kính bơi chuyên nghiệp" };
        var orderId = Guid.NewGuid();

        var orders = new List<Order>
        {
            new() { Id = orderId, Status = "COMPLETED", IsDeleted = false, CreatedAt = now }
        };
        var details = new List<OrderDetail>
        {
            new() { Id = Guid.NewGuid(), OrderId = orderId, ItemId = ttAdult.Id, ItemType = "TICKET", Quantity = 2, UnitPrice = 500_000m } // 1.000.000
        };
        var rentals = new List<Rental>
        {
            new() { Id = Guid.NewGuid(), OrderId = orderId, ProductId = productGoggles.Id, RentTime = now, FeeAmount = 30_000m }
        };
        var rentalTxs = new List<RentalTransaction>
        {
            new() { Id = Guid.NewGuid(), OrderId = orderId, ProductId = productGoggles.Id, ConfirmedAtUtc = now, RetainedAmount = 20_000m } // phạt hư hỏng giữ cọc
        };

        _reportOps.Setup(r => r.GetOrdersAsync(It.IsAny<CancellationToken>())).ReturnsAsync(orders);
        _reportOps.Setup(r => r.GetOrderDetailsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(details);
        _reportOps.Setup(r => r.GetTicketTypesAsync(It.IsAny<CancellationToken>())).ReturnsAsync([ttAdult]);
        _reportOps.Setup(r => r.GetRentalsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(rentals);
        _reportOps.Setup(r => r.GetRentalTransactionsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(rentalTxs);
        _reportOps.Setup(r => r.GetProductsAsync(It.IsAny<CancellationToken>())).ReturnsAsync([productGoggles]);

        var result = await CreateHandler().Handle(new GetRevenueStatisticsQuery { Period = "today" }, CancellationToken.None);

        Assert.Equal(1_000_000m, result.TicketRevenue);
        Assert.Equal(50_000m, result.RentalRevenue); // 30k fee + 20k retained
        Assert.Equal(1_050_000m, result.TotalRevenue);
        Assert.Equal(2, result.TotalTransactions); // 1 ticket order + 1 rental
        Assert.Equal(100.0, result.RevenueGrowthRate); // kỳ trước = 0 -> 100%

        Assert.Equal(2, result.TopItems.Count);
        Assert.Equal("Vé tháng người lớn", result.TopItems[0].Name);
        Assert.Equal("Kính bơi chuyên nghiệp", result.TopItems[1].Name);
    }

    [Fact(DisplayName = "UTC_RV03 (A) - Đơn hàng bị xóa mềm hoặc có trạng thái CANCELLED -> Loại bỏ khỏi doanh thu bán vé")]
    public async Task UTC_RV03_CancelledAndDeletedOrders_AreExcluded()
    {
        var now = DateTime.UtcNow;
        var tt = new TicketType { Id = Guid.NewGuid(), Name = "Vé lượt" };

        var validOrder = new Order { Id = Guid.NewGuid(), Status = "COMPLETED", IsDeleted = false, CreatedAt = now };
        var cancelledOrder = new Order { Id = Guid.NewGuid(), Status = "CANCELLED", IsDeleted = false, CreatedAt = now };
        var deletedOrder = new Order { Id = Guid.NewGuid(), Status = "COMPLETED", IsDeleted = true, CreatedAt = now };

        var details = new List<OrderDetail>
        {
            new() { Id = Guid.NewGuid(), OrderId = validOrder.Id, ItemId = tt.Id, ItemType = "TICKET", Quantity = 1, UnitPrice = 50_000m },
            new() { Id = Guid.NewGuid(), OrderId = cancelledOrder.Id, ItemId = tt.Id, ItemType = "TICKET", Quantity = 3, UnitPrice = 50_000m },
            new() { Id = Guid.NewGuid(), OrderId = deletedOrder.Id, ItemId = tt.Id, ItemType = "TICKET", Quantity = 2, UnitPrice = 50_000m }
        };

        _reportOps.Setup(r => r.GetOrdersAsync(It.IsAny<CancellationToken>())).ReturnsAsync([validOrder, cancelledOrder, deletedOrder]);
        _reportOps.Setup(r => r.GetOrderDetailsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(details);
        _reportOps.Setup(r => r.GetTicketTypesAsync(It.IsAny<CancellationToken>())).ReturnsAsync([tt]);
        _reportOps.Setup(r => r.GetRentalsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new List<Rental>());
        _reportOps.Setup(r => r.GetRentalTransactionsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new List<RentalTransaction>());
        _reportOps.Setup(r => r.GetProductsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new List<Product>());

        var result = await CreateHandler().Handle(new GetRevenueStatisticsQuery { Period = "today" }, CancellationToken.None);

        Assert.Equal(50_000m, result.TicketRevenue);
        Assert.Equal(50_000m, result.TotalRevenue);
    }

    [Fact(DisplayName = "UTC_RV04 (N) - So sánh doanh thu kỳ custom với kỳ liền trước -> Tính đúng phần trăm tăng trưởng")]
    public async Task UTC_RV04_CustomPeriodWithPreviousRevenue_ComputesGrowthRate()
    {
        var tt = new TicketType { Id = Guid.NewGuid(), Name = "Vé lượt" };
        var from = new DateTime(2026, 11, 10, 0, 0, 0, DateTimeKind.Utc);
        var to = new DateTime(2026, 11, 12, 0, 0, 0, DateTimeKind.Utc); // span = 3 ngày -> prev: 07/11..09/11

        var prevOrder = new Order { Id = Guid.NewGuid(), Status = "COMPLETED", CreatedAt = new DateTime(2026, 11, 8, 9, 0, 0, DateTimeKind.Utc) };
        var currOrder = new Order { Id = Guid.NewGuid(), Status = "COMPLETED", CreatedAt = new DateTime(2026, 11, 11, 9, 0, 0, DateTimeKind.Utc) };

        var details = new List<OrderDetail>
        {
            new() { Id = Guid.NewGuid(), OrderId = prevOrder.Id, ItemId = tt.Id, ItemType = "TICKET", Quantity = 2, UnitPrice = 100_000m }, // 200k
            new() { Id = Guid.NewGuid(), OrderId = currOrder.Id, ItemId = tt.Id, ItemType = "TICKET", Quantity = 3, UnitPrice = 100_000m }  // 300k (+50%)
        };

        _reportOps.Setup(r => r.GetOrdersAsync(It.IsAny<CancellationToken>())).ReturnsAsync([prevOrder, currOrder]);
        _reportOps.Setup(r => r.GetOrderDetailsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(details);
        _reportOps.Setup(r => r.GetTicketTypesAsync(It.IsAny<CancellationToken>())).ReturnsAsync([tt]);
        _reportOps.Setup(r => r.GetRentalsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new List<Rental>());
        _reportOps.Setup(r => r.GetRentalTransactionsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new List<RentalTransaction>());
        _reportOps.Setup(r => r.GetProductsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new List<Product>());

        var result = await CreateHandler().Handle(new GetRevenueStatisticsQuery
        {
            Period = "custom",
            FromDate = from,
            ToDate = to
        }, CancellationToken.None);

        Assert.Equal(300_000m, result.TotalRevenue);
        Assert.Equal(50.0, result.RevenueGrowthRate);
        Assert.Equal(3, result.DailyRevenues.Count);
    }
}
