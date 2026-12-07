using SmartPool.Application.Features.ManageWaterQuality.Services;
using Xunit;

namespace SmartPool.UnitTests.Features.ManageWaterQuality;

public sealed class WaterQualityTrendAnalyzerTests
{
    private static readonly DateOnly Day0 = new(2026, 11, 20);

    private static WaterQualityDailyReading[] Readings(
        (decimal Ph, decimal Cl, bool? Clear) d0,
        (decimal Ph, decimal Cl, bool? Clear) d1,
        (decimal Ph, decimal Cl, bool? Clear) d2) =>
    [
        new(Day0, d0.Ph, d0.Cl, d0.Clear),
        new(Day0.AddDays(1), d1.Ph, d1.Cl, d1.Clear),
        new(Day0.AddDays(2), d2.Ph, d2.Cl, d2.Clear),
    ];

    private static WaterQualityTrendAnalysisResult AnalyzePh(decimal ph0, decimal ph1, decimal ph2) =>
        WaterQualityTrendAnalyzer.AnalyzeThreeDayTrend(
            Readings((ph0, 2.00m, true), (ph1, 2.00m, true), (ph2, 2.00m, true)));

    private static WaterQualityTrendAnalysisResult AnalyzeChlorine(decimal cl0, decimal cl1, decimal cl2) =>
        WaterQualityTrendAnalyzer.AnalyzeThreeDayTrend(
            Readings((7.50m, cl0, true), (7.50m, cl1, true), (7.50m, cl2, true)));

    [Fact(DisplayName = "UTC_WQ_TREND01 (N) - Chuỗi 3 ngày 7.7 -> 7.6 -> 7.4 (trong ngưỡng) + ngày 3 hơi đục -> Phát hiện đi xuống, đề xuất kiểm tra, không đề xuất hóa chất")]
    public void AnalyzeThreeDayTrend_LeaderScenario_PhDropWithinRangeAndDay3Cloudy_DetectsAndRecommendsChecksOnly()
    {
        var readings = new[]
        {
            new WaterQualityDailyReading(new DateOnly(2026, 11, 20), 7.70m, 2.00m, true),
            new WaterQualityDailyReading(new DateOnly(2026, 11, 21), 7.60m, 2.00m, true),
            new WaterQualityDailyReading(new DateOnly(2026, 11, 22), 7.40m, 2.00m, false),
        };

        var result = WaterQualityTrendAnalyzer.AnalyzeThreeDayTrend(readings);

        Assert.True(result.IsDeteriorating);
        Assert.Contains(result.Findings, f => f.Contains("pH giảm liên tục 3 ngày"));
        Assert.Contains(result.Findings, f => f.Contains("hơi đục") || f.Contains("đục"));
        Assert.Empty(result.SuggestedChemicals);
        Assert.Contains("kiểm tra độ kiềm tổng (TA)", result.RecommendedChecks);
        Assert.Contains("kiểm tra hệ thống tuần hoàn và áp suất bộ lọc", result.RecommendedChecks);
        Assert.Contains("đo lại và tiếp tục theo dõi", result.RecommendedChecks);
        Assert.Contains("Chưa có căn cứ để tự động châm hóa chất", result.Summary);
        Assert.InRange(result.DutyNotes.Length, 1, 500);
        Assert.Empty(WaterQualityTrendAnalyzer.ParseSuggestedChemicalsFromNotes(result.DutyNotes));
    }

    [Fact(DisplayName = "UTC_WQ_TREND02 (N) - Cả 3 ngày Trong vắt và trong khung chuẩn nhưng pH & Clo giảm dần 3 ngày -> Phát hiện xu hướng, chỉ đề xuất kiểm tra")]
    public void AnalyzeThreeDayTrend_WithinLimitsAndClearButMonotonicDrops_DetectsPhAndChlorine()
    {
        var readings = new[]
        {
            new WaterQualityDailyReading(new DateOnly(2026, 11, 20), 7.70m, 2.60m, true),
            new WaterQualityDailyReading(new DateOnly(2026, 11, 21), 7.50m, 2.10m, true),
            new WaterQualityDailyReading(new DateOnly(2026, 11, 22), 7.30m, 1.70m, true),
        };

        var result = WaterQualityTrendAnalyzer.AnalyzeThreeDayTrend(readings);

        Assert.True(result.IsDeteriorating);
        Assert.Equal(WaterQualityTrendShape.Continuous, result.PhShape);
        Assert.Equal(WaterQualityTrendShape.Continuous, result.ChlorineShape);
        Assert.Empty(result.SuggestedChemicals);
        Assert.Contains("kiểm tra độ kiềm tổng (TA)", result.RecommendedChecks);
        Assert.Contains("kiểm tra hệ thống cấp Clo", result.RecommendedChecks);
    }

    [Fact(DisplayName = "UTC_WQ_TREND03 (N) - pH tăng liên tục 3 ngày (>= +0.20) -> Phát hiện tăng, đề xuất kiểm tra TA, không đề xuất Axit")]
    public void AnalyzeThreeDayTrend_PhRisingMonotonic_RecommendsChecksNotAcid()
    {
        var result = AnalyzePh(7.30m, 7.45m, 7.65m);

        Assert.True(result.IsDeteriorating);
        Assert.Contains(result.Findings, f => f.Contains("pH tăng liên tục 3 ngày"));
        Assert.Empty(result.SuggestedChemicals);
        Assert.Contains("kiểm tra độ kiềm tổng (TA) và nguyên nhân biến động pH", result.RecommendedChecks);
    }

    [Fact(DisplayName = "UTC_WQ_TREND04 (N) - 3 ngày ổn định trong ngưỡng -> Không kích hoạt đề xuất lịch trực bể")]
    public void AnalyzeThreeDayTrend_StableWithinLimits_ReturnsNotDeteriorating()
    {
        var readings = new[]
        {
            new WaterQualityDailyReading(new DateOnly(2026, 11, 20), 7.40m, 2.00m, true),
            new WaterQualityDailyReading(new DateOnly(2026, 11, 21), 7.50m, 2.10m, true),
            new WaterQualityDailyReading(new DateOnly(2026, 11, 22), 7.42m, 2.05m, true),
        };

        var result = WaterQualityTrendAnalyzer.AnalyzeThreeDayTrend(readings);

        Assert.False(result.IsDeteriorating);
        Assert.Empty(result.SuggestedChemicals);
        Assert.Empty(result.RecommendedChecks);
        Assert.Equal(string.Empty, result.DutyNotes);
    }

    [Fact(DisplayName = "UTC_WQ_TREND05 (B) - Dữ liệu bị ngắt quãng ngày -> Không xét xu hướng 3 ngày liên tiếp")]
    public void AnalyzeThreeDayTrend_NonConsecutiveDates_ReturnsNotDeteriorating()
    {
        var readings = new[]
        {
            new WaterQualityDailyReading(new DateOnly(2026, 11, 19), 7.70m, 2.50m, true),
            new WaterQualityDailyReading(new DateOnly(2026, 11, 21), 7.50m, 2.00m, true),
            new WaterQualityDailyReading(new DateOnly(2026, 11, 22), 7.30m, 1.50m, false),
        };

        var result = WaterQualityTrendAnalyzer.AnalyzeThreeDayTrend(readings);

        Assert.False(result.IsDeteriorating);
    }

    public static TheoryData<decimal, decimal, decimal, WaterQualityTrendShape, bool> PhFallingCases => new()
    {
        { 7.6m, 7.6m, 7.4m, WaterQualityTrendShape.Continuous, true },
        { 7.6m, 7.4m, 7.2m, WaterQualityTrendShape.Continuous, true },
        { 7.7m, 7.3m, 7.4m, WaterQualityTrendShape.WithFluctuation, true },
        { 7.8m, 7.2m, 7.6m, WaterQualityTrendShape.StrongFluctuation, false },
        // Ranh giới độ lệch: 0.20 là dao động mạnh, 0.19 vẫn là dao động nhẹ.
        { 7.6m, 7.2m, 7.4m, WaterQualityTrendShape.StrongFluctuation, false },
        { 7.6m, 7.21m, 7.4m, WaterQualityTrendShape.WithFluctuation, true },
    };

    [Theory(DisplayName = "UTC_WQ_TREND06 (N) - pH giảm: phân loại giảm liên tục / có dao động / dao động mạnh")]
    [MemberData(nameof(PhFallingCases))]
    public void AnalyzeThreeDayTrend_PhFalling_ClassifiesShape(
        decimal ph0, decimal ph1, decimal ph2, WaterQualityTrendShape expectedShape, bool expectedDeteriorating)
    {
        var result = AnalyzePh(ph0, ph1, ph2);

        Assert.Equal(expectedShape, result.PhShape);
        Assert.Equal(expectedDeteriorating, result.IsDeteriorating);
        Assert.Empty(result.SuggestedChemicals);
        if (expectedShape == WaterQualityTrendShape.StrongFluctuation)
        {
            Assert.Contains(result.Observations, o => o.Contains("pH dao động mạnh"));
            Assert.Empty(result.Findings);
        }
        else if (expectedShape == WaterQualityTrendShape.WithFluctuation)
        {
            Assert.Contains(result.Findings, f => f.Contains("pH giảm tổng thể 3 ngày nhưng có dao động"));
        }
        else
        {
            Assert.Contains(result.Findings, f => f.Contains("pH giảm liên tục 3 ngày"));
        }
    }

    public static TheoryData<decimal, decimal, decimal, WaterQualityTrendShape, bool> PhRisingCases => new()
    {
        { 7.4m, 7.4m, 7.6m, WaterQualityTrendShape.Continuous, true },
        { 7.4m, 7.6m, 7.7m, WaterQualityTrendShape.Continuous, true },
        { 7.3m, 7.2m, 7.6m, WaterQualityTrendShape.WithFluctuation, true },
        { 7.2m, 7.8m, 7.4m, WaterQualityTrendShape.StrongFluctuation, false },
    };

    [Theory(DisplayName = "UTC_WQ_TREND07 (N) - pH tăng: phân loại tăng liên tục / có dao động / dao động mạnh")]
    [MemberData(nameof(PhRisingCases))]
    public void AnalyzeThreeDayTrend_PhRising_ClassifiesShape(
        decimal ph0, decimal ph1, decimal ph2, WaterQualityTrendShape expectedShape, bool expectedDeteriorating)
    {
        var result = AnalyzePh(ph0, ph1, ph2);

        Assert.Equal(expectedShape, result.PhShape);
        Assert.Equal(expectedDeteriorating, result.IsDeteriorating);
        Assert.Empty(result.SuggestedChemicals);
        if (expectedShape == WaterQualityTrendShape.WithFluctuation)
        {
            Assert.Contains(result.Findings, f => f.Contains("pH tăng tổng thể 3 ngày nhưng có dao động"));
        }
    }

    public static TheoryData<decimal, decimal, decimal> PhBelowThresholdCases => new()
    {
        { 7.5m, 7.4m, 7.5m },
        { 7.6m, 7.5m, 7.5m },
        { 7.5m, 7.5m, 7.5m },
        { 7.5m, 7.6m, 7.5m },
    };

    [Theory(DisplayName = "UTC_WQ_TREND08 (B) - pH biến thiên chưa đạt ngưỡng 0.20 -> Không phát hiện xu hướng")]
    [MemberData(nameof(PhBelowThresholdCases))]
    public void AnalyzeThreeDayTrend_PhBelowThreshold_NotDeteriorating(decimal ph0, decimal ph1, decimal ph2)
    {
        var result = AnalyzePh(ph0, ph1, ph2);

        Assert.False(result.IsDeteriorating);
        Assert.Equal(WaterQualityTrendShape.None, result.PhShape);
        Assert.Empty(result.Findings);
    }

    public static TheoryData<decimal, decimal, decimal, WaterQualityTrendShape, bool> ChlorineCases => new()
    {
        // Giảm liên tục: tổng giảm đúng ngưỡng 0.40
        { 2.5m, 2.3m, 2.1m, WaterQualityTrendShape.Continuous, true },
        // Giảm liên tục và gần vùng thấp
        { 1.8m, 1.5m, 1.2m, WaterQualityTrendShape.Continuous, true },
        // Điều kiện gần vùng thấp: Clo ngày D <= 1.40 và giảm >= 0.25
        { 1.6m, 1.5m, 1.3m, WaterQualityTrendShape.Continuous, true },
        // Giảm có dao động: ngày giữa lệch 0.1 (< 0.40)
        { 2.6m, 2.0m, 2.1m, WaterQualityTrendShape.WithFluctuation, true },
        // Dao động mạnh: ngày giữa lệch 0.6 (>= 0.40) -> chỉ ghi nhận
        { 2.8m, 1.8m, 2.4m, WaterQualityTrendShape.StrongFluctuation, false },
        // Chưa đạt ngưỡng giảm tích lũy 0.40 và Clo ngày D còn cao hơn 1.40
        { 2.0m, 1.9m, 1.8m, WaterQualityTrendShape.None, false },
        // Clo tăng: không phải xu hướng giảm
        { 1.5m, 1.6m, 1.7m, WaterQualityTrendShape.None, false },
    };

    [Theory(DisplayName = "UTC_WQ_TREND09 (N) - Clo tự do: phân loại giảm liên tục / có dao động / dao động mạnh / chưa đạt ngưỡng")]
    [MemberData(nameof(ChlorineCases))]
    public void AnalyzeThreeDayTrend_Chlorine_ClassifiesShape(
        decimal cl0, decimal cl1, decimal cl2, WaterQualityTrendShape expectedShape, bool expectedDeteriorating)
    {
        var result = AnalyzeChlorine(cl0, cl1, cl2);

        Assert.Equal(expectedShape, result.ChlorineShape);
        Assert.Equal(expectedDeteriorating, result.IsDeteriorating);
        Assert.Equal(WaterQualityTrendShape.None, result.PhShape);
        Assert.Empty(result.SuggestedChemicals);
        if (expectedShape == WaterQualityTrendShape.StrongFluctuation)
        {
            Assert.Contains(result.Observations, o => o.Contains("Clo tự do dao động mạnh"));
        }
        else if (expectedShape == WaterQualityTrendShape.WithFluctuation)
        {
            Assert.Contains(result.Findings, f => f.Contains("Clo tự do giảm tổng thể 3 ngày nhưng có dao động"));
        }
        else if (expectedShape == WaterQualityTrendShape.Continuous)
        {
            Assert.Contains(result.Findings, f => f.Contains("Clo tự do giảm liên tục 3 ngày"));
        }
    }

    [Fact(DisplayName = "UTC_WQ_TREND10 (N) - Dao động mạnh ở pH nhưng Clo giảm đều -> Vẫn phát hiện theo Clo và ghi nhận thêm dao động pH")]
    public void AnalyzeThreeDayTrend_PhStrongFluctuationWithChlorineDrop_RecordsObservation()
    {
        var result = WaterQualityTrendAnalyzer.AnalyzeThreeDayTrend(
            Readings((7.8m, 2.6m, true), (7.2m, 2.3m, true), (7.6m, 2.0m, true)));

        Assert.True(result.IsDeteriorating);
        Assert.Equal(WaterQualityTrendShape.StrongFluctuation, result.PhShape);
        Assert.Equal(WaterQualityTrendShape.Continuous, result.ChlorineShape);
        Assert.Single(result.Findings, f => f.Contains("Clo tự do giảm liên tục 3 ngày"));
        Assert.Contains(result.Observations, o => o.Contains("pH dao động mạnh"));
        Assert.Contains("Ghi nhận thêm", result.Summary);
        Assert.InRange(result.DutyNotes.Length, 1, 500);
    }

    [Theory(DisplayName = "UTC_WQ_TREND11 (N) - Độ trong: đục lặp lại >= 2/3 ngày -> Phát hiện đục lặp lại")]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    public void AnalyzeThreeDayTrend_RepeatedCloudy_Detected(bool clear0, bool clear1, bool clear2)
    {
        var result = WaterQualityTrendAnalyzer.AnalyzeThreeDayTrend(
            Readings((7.5m, 2.0m, clear0), (7.5m, 2.0m, clear1), (7.5m, 2.0m, clear2)));

        Assert.True(result.IsDeteriorating);
        Assert.Contains(result.Findings, f => f.Contains("Độ trong kém trong"));
        Assert.Empty(result.SuggestedChemicals);
        Assert.Contains("kiểm tra hệ thống tuần hoàn và áp suất bộ lọc", result.RecommendedChecks);
    }

    [Theory(DisplayName = "UTC_WQ_TREND12 (B) - Độ trong: chỉ đục ngày cuối khi hóa học ổn định, hoặc không đục -> Không phát hiện xu hướng")]
    [InlineData(true, true, true)]
    [InlineData(true, true, false)]
    public void AnalyzeThreeDayTrend_NoRepeatedCloudy_NotDetected(bool clear0, bool clear1, bool clear2)
    {
        var result = WaterQualityTrendAnalyzer.AnalyzeThreeDayTrend(
            Readings((7.5m, 2.0m, clear0), (7.5m, 2.0m, clear1), (7.5m, 2.0m, clear2)));

        Assert.False(result.IsDeteriorating);
    }

    [Fact(DisplayName = "UTC_WQ_TREND13 (B) - Ghi chú lịch trực cũ còn marker hóa chất vẫn đọc được để tương thích dữ liệu đã lưu")]
    public void ParseNotes_LegacyChemicalMarker_StillParsed()
    {
        const string legacy = "Xu hướng 3 ngày (20/11–22/11): pH giảm liên tục 3 ngày. | Hóa chất đề xuất: Soda Ash (Na2CO3), Trợ lắng PAC / Phèn nhôm";

        var chemicals = WaterQualityTrendAnalyzer.ParseSuggestedChemicalsFromNotes(legacy);
        var summary = WaterQualityTrendAnalyzer.ExtractTrendSummaryFromNotes(legacy);

        Assert.Equal(new[] { "Soda Ash (Na2CO3)", "Trợ lắng PAC / Phèn nhôm" }, chemicals);
        Assert.Equal("Xu hướng 3 ngày (20/11–22/11): pH giảm liên tục 3 ngày.", summary);
    }
}
