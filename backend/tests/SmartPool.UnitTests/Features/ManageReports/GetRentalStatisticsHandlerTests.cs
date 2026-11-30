using Moq;
using SmartPool.Application.Features.ManageReports.Queries.GetRentalStatistics;
using SmartPool.Application.Interfaces.Repositories;
using SmartPool.Domain.Entities;
using Xunit;

namespace SmartPool.UnitTests.Features.ManageReports;

public sealed class GetRentalStatisticsHandlerTests
{
    private readonly Mock<IReportOperations> _reportOps = new();

    private GetRentalStatisticsHandler CreateHandler() => new(_reportOps.Object);

    [Fact(DisplayName = "UTC_RN01 (N) - Không có lượt thuê đồ trong kỳ -> Trả về các chỉ số bằng 0")]
    public async Task UTC_RN01_EmptyRentals_ReturnsZeroMetrics()
    {
        _reportOps.Setup(r => r.GetProductsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new List<Product>());
        _reportOps.Setup(r => r.GetRentalsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new List<Rental>());
        _reportOps.Setup(r => r.GetRentalTransactionsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new List<RentalTransaction>());

        var result = await CreateHandler().Handle(new GetRentalStatisticsQuery { Period = "today" }, CancellationToken.None);

        Assert.Equal(0, result.TotalRentals);
        Assert.Equal(0, result.ActiveRentals);
        Assert.Equal(0, result.ReturnedRentals);
        Assert.Equal(0, result.DamagedOrLostRentals);
        Assert.Equal(0m, result.TotalFee);
        Assert.Equal(0m, result.DepositHeld);
        Assert.Equal(0m, result.RetainedAmount);
        Assert.Equal(0m, result.RefundedAmount);
        Assert.Single(result.DailyStats);
    }

    [Fact(DisplayName = "UTC_RN02 (N) - Đầy đủ trạng thái thuê (Renting, Returned, Damaged, Lost) -> Thống kê đúng KPI, cọc và hoàn tiền")]
    public async Task UTC_RN02_VariousStatuses_CalculatesCountsDepositsAndSettlements()
    {
        var now = DateTime.UtcNow;
        var floatRing = new Product { Id = Guid.NewGuid(), Name = "Phao bơi người lớn" };
        var missingProductId = Guid.NewGuid();

        var rentals = new List<Rental>
        {
            new() { Id = Guid.NewGuid(), ProductId = floatRing.Id, RentTime = now.AddMinutes(-30), FeeAmount = 20_000m, DepositAmount = 50_000m, Status = null }, // mặc định Renting
            new() { Id = Guid.NewGuid(), ProductId = floatRing.Id, RentTime = now.AddMinutes(-60), ReturnTime = now.AddMinutes(-10), FeeAmount = 20_000m, DepositAmount = 50_000m, Status = "Returned" },
            new() { Id = Guid.NewGuid(), ProductId = missingProductId, ProductNameSnapshot = "Kính lặn cao cấp", RentTime = now.AddMinutes(-90), FeeAmount = 30_000m, DepositAmount = 100_000m, Status = "Damaged" },
            new() { Id = Guid.NewGuid(), ProductId = missingProductId, ProductNameSnapshot = "Kính lặn cao cấp", RentTime = now.AddDays(-10), FeeAmount = 30_000m, DepositAmount = 100_000m, Status = "Lost" } // ngoài kỳ today
        };

        var txs = new List<RentalTransaction>
        {
            new() { Id = Guid.NewGuid(), ConfirmedAtUtc = now.AddMinutes(-10), RefundAmount = 50_000m, RetainedAmount = 0m },
            new() { Id = Guid.NewGuid(), ConfirmedAtUtc = now.AddMinutes(-5), RefundAmount = 60_000m, RetainedAmount = 40_000m }
        };

        _reportOps.Setup(r => r.GetProductsAsync(It.IsAny<CancellationToken>())).ReturnsAsync([floatRing]);
        _reportOps.Setup(r => r.GetRentalsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(rentals);
        _reportOps.Setup(r => r.GetRentalTransactionsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(txs);

        var result = await CreateHandler().Handle(new GetRentalStatisticsQuery { Period = "today" }, CancellationToken.None);

        Assert.Equal(3, result.TotalRentals);
        Assert.Equal(1, result.ActiveRentals);
        Assert.Equal(1, result.ReturnedRentals);
        Assert.Equal(1, result.DamagedOrLostRentals);
        Assert.Equal(70_000m, result.TotalFee); // 20k + 20k + 30k
        Assert.Equal(50_000m, result.DepositHeld); // chỉ tính đơn đang Renting
        Assert.Equal(40_000m, result.RetainedAmount);
        Assert.Equal(110_000m, result.RefundedAmount);

        Assert.Equal(2, result.TopProducts.Count);
        Assert.Equal("Phao bơi người lớn", result.TopProducts[0].Name);
        Assert.Contains(result.RecentRentals, r => r.ProductName == "Kính lặn cao cấp" && r.ReturnTime == "—");
    }

    [Fact(DisplayName = "UTC_RN03 (N) - Bộ lọc custom FromDate..ToDate -> Chỉ tính các lượt thuê nằm trong khoảng ngày")]
    public async Task UTC_RN03_CustomPeriod_FiltersByExactDateRange()
    {
        var prod = new Product { Id = Guid.NewGuid(), Name = "Áo phao trẻ em" };
        var from = new DateTime(2026, 11, 15, 0, 0, 0, DateTimeKind.Utc);
        var to = new DateTime(2026, 11, 16, 0, 0, 0, DateTimeKind.Utc);

        var inRange = new Rental { Id = Guid.NewGuid(), ProductId = prod.Id, RentTime = new DateTime(2026, 11, 16, 15, 0, 0, DateTimeKind.Utc), FeeAmount = 15_000m, Status = "Completed" };
        var outOfRange = new Rental { Id = Guid.NewGuid(), ProductId = prod.Id, RentTime = new DateTime(2026, 11, 14, 15, 0, 0, DateTimeKind.Utc), FeeAmount = 15_000m, Status = "Completed" };

        _reportOps.Setup(r => r.GetProductsAsync(It.IsAny<CancellationToken>())).ReturnsAsync([prod]);
        _reportOps.Setup(r => r.GetRentalsAsync(It.IsAny<CancellationToken>())).ReturnsAsync([inRange, outOfRange]);
        _reportOps.Setup(r => r.GetRentalTransactionsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new List<RentalTransaction>());

        var result = await CreateHandler().Handle(new GetRentalStatisticsQuery
        {
            Period = "custom",
            FromDate = from,
            ToDate = to
        }, CancellationToken.None);

        Assert.Equal(1, result.TotalRentals);
        Assert.Equal(1, result.ReturnedRentals);
        Assert.Equal(15_000m, result.TotalFee);
        Assert.Equal(2, result.DailyStats.Count);
    }
}
