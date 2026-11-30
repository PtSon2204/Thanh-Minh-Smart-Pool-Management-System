using Moq;
using SmartPool.Application.Features.ManageReports.Queries.GetIncidentStatistics;
using SmartPool.Application.Interfaces.Repositories;
using SmartPool.Domain.Entities;
using Xunit;

namespace SmartPool.UnitTests.Features.ManageReports;

public sealed class GetIncidentStatisticsHandlerTests
{
    private readonly Mock<IReportOperations> _reportOps = new();

    private GetIncidentStatisticsHandler CreateHandler() => new(_reportOps.Object);

    [Fact(DisplayName = "UTC_IN01 (N) - Không có sự cố nào -> Trả về 0 sự cố, MTTR mặc định 2.4 giờ và đủ 6 tháng xu hướng")]
    public async Task UTC_IN01_EmptyIncidents_ReturnsZeroAndDefaultMttr()
    {
        _reportOps.Setup(r => r.GetIncidentsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new List<Incident>());
        _reportOps.Setup(r => r.GetUsersAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new List<User>());
        _reportOps.Setup(r => r.GetUserProfilesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new List<UserProfile>());

        var result = await CreateHandler().Handle(new GetIncidentStatisticsQuery { Filter = "all" }, CancellationToken.None);

        Assert.Equal(0, result.TotalIncidents);
        Assert.Equal(0, result.ResolvedIncidents);
        Assert.Equal(0.0, result.ResolvedPercentage);
        Assert.Equal(0, result.InProgressIncidents);
        Assert.Equal(2.4, result.AverageResolutionTimeHours);
        Assert.Equal(6, result.MonthlyTrends.Count);
        Assert.Empty(result.RecentIncidents);
    }

    [Fact(DisplayName = "UTC_IN02 (N) - Phân loại tự động 4 nhóm sự cố, tính tỷ lệ xử lý, MTTR và so sánh tháng trước")]
    public async Task UTC_IN02_MixedIncidents_ClassifiesCategoriesAndCalculatesKpis()
    {
        var now = DateTime.UtcNow;
        var lastMonth = now.AddMonths(-1);
        var staffWithProfileId = Guid.NewGuid();
        var staffUsernameOnlyId = Guid.NewGuid();

        var incidents = new List<Incident>
        {
            // 1. Thiết bị - đã giải quyết trong 2 giờ (tháng hiện tại)
            new()
            {
                Id = Guid.NewGuid(),
                Title = "Rò rỉ máy bơm tuần hoàn",
                Description = " Áp suất giảm nhẹ",
                SeverityLevel = "CRITICAL",
                Status = "RESOLVED",
                ReportedBy = staffWithProfileId,
                IncidentTime = now.AddHours(-3),
                CreatedAt = now,
                UpdatedAt = now.AddHours(-1)
            },
            // 2. Chất lượng nước - đã giải quyết trong 30 phút (tháng hiện tại)
            new()
            {
                Id = Guid.NewGuid(),
                Title = "Chỉ số pH giảm thấp",
                Description = "Cần châm hóa chất cân bằng",
                SeverityLevel = "HIGH",
                Status = "RESOLVED",
                ReportedBy = staffUsernameOnlyId,
                IncidentTime = now.AddMinutes(-45),
                CreatedAt = now,
                UpdatedAt = now.AddMinutes(-15)
            },
            // 3. Cứu hộ - đang xử lý (tháng trước)
            new()
            {
                Id = Guid.NewGuid(),
                Title = "Khách bị chuột rút ở làn bơi sâu",
                SeverityLevel = "MEDIUM",
                Status = "IN_PROGRESS",
                ReportedBy = null,
                IncidentTime = lastMonth,
                CreatedAt = lastMonth
            },
            // 4. Dịch vụ/Khiếu nại - chờ tiếp nhận (tháng trước)
            new()
            {
                Id = Guid.NewGuid(),
                Title = "Tủ gửi đồ bị kẹt chìa khóa",
                SeverityLevel = "LOW",
                Status = "PENDING",
                IncidentTime = lastMonth,
                CreatedAt = lastMonth
            }
        };

        _reportOps.Setup(r => r.GetIncidentsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(incidents);
        _reportOps.Setup(r => r.GetUsersAsync(It.IsAny<CancellationToken>())).ReturnsAsync(
        [
            new User { Id = staffWithProfileId, Username = "le_van_c" },
            new User { Id = staffUsernameOnlyId, Username = "tran_van_d" }
        ]);
        _reportOps.Setup(r => r.GetUserProfilesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(
        [
            new UserProfile { UserId = staffWithProfileId, FullName = "Lê Văn C" }
        ]);

        var result = await CreateHandler().Handle(new GetIncidentStatisticsQuery { Filter = "all" }, CancellationToken.None);

        Assert.Equal(4, result.TotalIncidents);
        Assert.Equal(2, result.ResolvedIncidents);
        Assert.Equal(50.0, result.ResolvedPercentage);
        Assert.Equal(2, result.InProgressIncidents); // IN_PROGRESS + PENDING
        Assert.Equal(1.2, result.AverageResolutionTimeHours); // Math.Round(1.25, 1) = 1.2 (ToEven)
        Assert.Equal("+0% so với tháng trước", result.ComparisonWithLastMonth); // 2 tháng này vs 2 tháng trước
        Assert.Equal(4, result.CategoryDistributions.Count);

        var pumpIncident = result.RecentIncidents.First(i => i.Title.Contains("máy bơm"));
        Assert.Equal("Lê Văn C", pumpIncident.HandlerStaffName);
        Assert.Equal("Khẩn cấp", pumpIncident.SeverityLevel);
        Assert.Equal("2 giờ", pumpIncident.ResolutionTime);

        var waterIncident = result.RecentIncidents.First(i => i.Title.Contains("pH"));
        Assert.Equal("tran_van_d", waterIncident.HandlerStaffName);
        Assert.Equal("30 phút", waterIncident.ResolutionTime);

        var safetyIncident = result.RecentIncidents.First(i => i.Title.Contains("chuột rút"));
        Assert.Equal("Chưa phân công", safetyIncident.HandlerStaffName);
        Assert.Equal("Đang tiến hành", safetyIncident.ResolutionTime);
    }

    [Fact(DisplayName = "UTC_IN03 (N) - Bộ lọc critical_urgent và in_progress lọc đúng danh sách nhật ký sự cố")]
    public async Task UTC_IN03_Filters_CriticalUrgentAndInProgress_FilterRecentListProperly()
    {
        var now = DateTime.UtcNow;
        var incidents = new List<Incident>
        {
            new() { Id = Guid.NewGuid(), Title = "Sự cố bơm lọc", SeverityLevel = "CRITICAL", Status = "RESOLVED", IncidentTime = now },
            new() { Id = Guid.NewGuid(), Title = "Sự cố nhẹ", SeverityLevel = "LOW", Status = "IN_PROGRESS", IncidentTime = now.AddMinutes(-10) }
        };

        _reportOps.Setup(r => r.GetIncidentsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(incidents);
        _reportOps.Setup(r => r.GetUsersAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new List<User>());
        _reportOps.Setup(r => r.GetUserProfilesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new List<UserProfile>());

        var handler = CreateHandler();

        var criticalOnly = await handler.Handle(new GetIncidentStatisticsQuery { Filter = "critical_urgent" }, CancellationToken.None);
        Assert.Single(criticalOnly.RecentIncidents);
        Assert.Equal("Khẩn cấp", criticalOnly.RecentIncidents[0].SeverityLevel);

        var inProgressOnly = await handler.Handle(new GetIncidentStatisticsQuery { Filter = "in_progress" }, CancellationToken.None);
        Assert.Single(inProgressOnly.RecentIncidents);
        Assert.Equal("Đang xử lý", inProgressOnly.RecentIncidents[0].Status);
    }
}
