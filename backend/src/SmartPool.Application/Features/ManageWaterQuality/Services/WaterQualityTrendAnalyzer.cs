namespace SmartPool.Application.Features.ManageWaterQuality.Services;

public sealed record WaterQualityDailyReading(
    DateOnly Date,
    decimal PhValue,
    decimal FreeChlorineMgL,
    bool? IsWaterClear);

/// <summary>
/// Hình dạng biến thiên của một chỉ số trong cửa sổ 3 ngày.
/// </summary>
public enum WaterQualityTrendShape
{
    /// <summary>Không có xu hướng đạt ngưỡng cho chỉ số này.</summary>
    None,

    /// <summary>Biến thiên cùng một chiều, ngày giữa nằm trong khoảng hai đầu mút.</summary>
    Continuous,

    /// <summary>Tổng biến thiên đạt ngưỡng nhưng ngày giữa lệch nhẹ ra ngoài khoảng hai đầu mút.</summary>
    WithFluctuation,

    /// <summary>Ngày giữa lệch mạnh: chỉ ghi nhận, chưa đủ cơ sở kết luận xu hướng.</summary>
    StrongFluctuation
}

public sealed class WaterQualityTrendAnalysisResult
{
    public bool IsDeteriorating { get; set; }
    public List<string> Findings { get; set; } = new();

    /// <summary>
    /// Giữ lại để tương thích DTO/FE. Phân tích xu hướng không còn đề xuất hóa chất;
    /// khuyến nghị theo chỉ số hiện tại do <see cref="IWaterQualityEvaluator"/> đảm nhiệm.
    /// </summary>
    public List<string> SuggestedChemicals { get; set; } = new();

    /// <summary>Các việc cần kiểm tra khi có xu hướng (đo lại, kiểm tra TA, hệ thống lọc...).</summary>
    public List<string> RecommendedChecks { get; set; } = new();

    /// <summary>Các ghi nhận chưa đủ để kết luận xu hướng (ví dụ dao động mạnh).</summary>
    public List<string> Observations { get; set; } = new();

    public WaterQualityTrendShape PhShape { get; set; }
    public WaterQualityTrendShape ChlorineShape { get; set; }
    public string Summary { get; set; } = string.Empty;
    public string DutyNotes { get; set; } = string.Empty;
    public List<WaterQualityDailyReading> EvaluatedDays { get; set; } = new();
}

/// <summary>
/// Phân tích xu hướng chất lượng nước trong 3 ngày lịch liên tiếp (D-2, D-1, D).
/// Đây là quy tắc cảnh báo sớm do nhóm thiết kế (ngưỡng nằm trong <see cref="WaterQualityConstants"/>),
/// không phải công thức bắt buộc của tiêu chuẩn vận hành bể bơi.
/// Xu hướng chỉ dẫn tới việc kiểm tra, đo lại và theo dõi; hệ thống không tự kết luận cần châm hóa chất.
/// </summary>
public static class WaterQualityTrendAnalyzer
{
    private const string TrendPrefix = "Xu hướng 3 ngày";
    private const string ChemicalMarker = "| Hóa chất đề xuất:";
    private const int MaxDutyNotesLength = 490;

    public static WaterQualityTrendAnalysisResult AnalyzeThreeDayTrend(
        IReadOnlyList<WaterQualityDailyReading> orderedReadings)
    {
        var result = new WaterQualityTrendAnalysisResult();
        if (orderedReadings is null || orderedReadings.Count < WaterQualityConstants.TrendWindowDays)
        {
            return result;
        }

        var d0 = orderedReadings[^3];
        var d1 = orderedReadings[^2];
        var d2 = orderedReadings[^1];

        // Chỉ xét 3 ngày lịch liên tiếp D-2, D-1, D
        if (d1.Date != d0.Date.AddDays(1) || d2.Date != d1.Date.AddDays(1))
        {
            return result;
        }

        result.EvaluatedDays = [d0, d1, d2];

        var phDrop = d0.PhValue - d2.PhValue;
        var phRise = d2.PhValue - d0.PhValue;
        var phRisingStrictly = d0.PhValue < d1.PhValue && d1.PhValue < d2.PhValue;
        var clDrop = d0.FreeChlorineMgL - d2.FreeChlorineMgL;

        var day3Cloudy = d2.IsWaterClear == false;
        var cloudyCount = new[] { d0, d1, d2 }.Count(x => x.IsWaterClear == false);
        var hasPhOrChlorineSlip = d2.PhValue < d1.PhValue
            || d2.PhValue < d0.PhValue
            || d2.FreeChlorineMgL < d1.FreeChlorineMgL
            || d2.FreeChlorineMgL < d0.FreeChlorineMgL
            || (phRisingStrictly && phRise > 0m);

        // 1-2. pH giảm hoặc tăng trong 3 ngày
        var phOvershoot = MiddleOvershoot(d0.PhValue, d1.PhValue, d2.PhValue);
        if (phOvershoot >= WaterQualityConstants.TrendPhFluctuationThreshold)
        {
            result.PhShape = WaterQualityTrendShape.StrongFluctuation;
            result.Observations.Add(
                $"pH dao động mạnh ({d0.PhValue:F2} → {d1.PhValue:F2} → {d2.PhValue:F2}, ngày giữa lệch {phOvershoot:F2} so với hai đầu), chưa đủ cơ sở kết luận xu hướng");
        }
        else
        {
            var phShape = phOvershoot > 0m ? WaterQualityTrendShape.WithFluctuation : WaterQualityTrendShape.Continuous;
            var phSeries = $"{d0.PhValue:F2} → {d1.PhValue:F2} → {d2.PhValue:F2}";

            if (phDrop > 0m && (phDrop >= WaterQualityConstants.TrendPhMinCumulativeDelta || day3Cloudy))
            {
                result.PhShape = phShape;
                result.Findings.Add(phShape == WaterQualityTrendShape.Continuous
                    ? $"pH giảm liên tục 3 ngày ({phSeries}, -{phDrop:F2})"
                    : $"pH giảm tổng thể 3 ngày nhưng có dao động ({phSeries}, -{phDrop:F2})");
                AddUnique(result.RecommendedChecks, "kiểm tra lại phép đo pH");
                AddUnique(result.RecommendedChecks, "kiểm tra độ kiềm tổng (TA)");
            }
            else if (phRise > 0m && (phRise >= WaterQualityConstants.TrendPhMinCumulativeDelta || day3Cloudy))
            {
                result.PhShape = phShape;
                result.Findings.Add(phShape == WaterQualityTrendShape.Continuous
                    ? $"pH tăng liên tục 3 ngày ({phSeries}, +{phRise:F2})"
                    : $"pH tăng tổng thể 3 ngày nhưng có dao động ({phSeries}, +{phRise:F2})");
                AddUnique(result.RecommendedChecks, "kiểm tra lại phép đo pH");
                AddUnique(result.RecommendedChecks, "kiểm tra độ kiềm tổng (TA) và nguyên nhân biến động pH");
            }
        }

        // 3. Clo tự do suy giảm trong 3 ngày (tải hữu cơ / tiêu hao clo nhanh)
        var clOvershoot = MiddleOvershoot(d0.FreeChlorineMgL, d1.FreeChlorineMgL, d2.FreeChlorineMgL);
        if (clOvershoot >= WaterQualityConstants.TrendChlorineFluctuationThreshold)
        {
            result.ChlorineShape = WaterQualityTrendShape.StrongFluctuation;
            result.Observations.Add(
                $"Clo tự do dao động mạnh ({d0.FreeChlorineMgL:F2} → {d1.FreeChlorineMgL:F2} → {d2.FreeChlorineMgL:F2} mg/L, ngày giữa lệch {clOvershoot:F2} so với hai đầu), chưa đủ cơ sở kết luận xu hướng");
        }
        else if (clDrop > 0m
            && (clDrop >= WaterQualityConstants.TrendChlorineMinCumulativeDrop
                || (d2.FreeChlorineMgL <= WaterQualityConstants.TrendChlorineLowMargin
                    && clDrop >= WaterQualityConstants.TrendChlorineLowBufferDrop)
                || day3Cloudy))
        {
            result.ChlorineShape = clOvershoot > 0m
                ? WaterQualityTrendShape.WithFluctuation
                : WaterQualityTrendShape.Continuous;
            var clSeries = $"{d0.FreeChlorineMgL:F2} → {d1.FreeChlorineMgL:F2} → {d2.FreeChlorineMgL:F2} mg/L";
            result.Findings.Add(result.ChlorineShape == WaterQualityTrendShape.Continuous
                ? $"Clo tự do giảm liên tục 3 ngày ({clSeries}, -{clDrop:F2})"
                : $"Clo tự do giảm tổng thể 3 ngày nhưng có dao động ({clSeries}, -{clDrop:F2})");
            AddUnique(result.RecommendedChecks, "kiểm tra tải lượng người bơi");
            AddUnique(result.RecommendedChecks, "kiểm tra hệ thống cấp Clo");
        }

        // 4. Độ trong suy giảm ở ngày thứ 3 (hoặc đục nhiều ngày trong chuỗi 3 ngày)
        if (day3Cloudy && (cloudyCount >= 2 || hasPhOrChlorineSlip))
        {
            result.Findings.Add(cloudyCount >= 2
                ? $"Độ trong kém trong {cloudyCount}/3 ngày gần nhất (ngày {d2.Date:dd/MM} nước bị đục)"
                : $"Nước chuyển sang hơi đục / có cặn ở ngày thứ 3 ({d2.Date:dd/MM})");
            AddUnique(result.RecommendedChecks, "kiểm tra hệ thống tuần hoàn và áp suất bộ lọc");
            AddUnique(result.RecommendedChecks, "kiểm tra pH và Clo");
        }

        if (result.Findings.Count == 0)
        {
            return result;
        }

        result.IsDeteriorating = true;
        AddUnique(result.RecommendedChecks, "đo lại và tiếp tục theo dõi");

        var findingsText = string.Join("; ", result.Findings);
        var summary = $"{TrendPrefix} ({d0.Date:dd/MM}–{d2.Date:dd/MM}): {findingsText}. " +
            $"Đề nghị: {string.Join(", ", result.RecommendedChecks)}. " +
            "Chưa có căn cứ để tự động châm hóa chất chỉ dựa trên xu hướng.";
        if (result.Observations.Count > 0)
        {
            summary += $" Ghi nhận thêm: {string.Join("; ", result.Observations)}.";
        }

        result.Summary = summary;
        result.DutyNotes = summary.Length <= MaxDutyNotesLength
            ? summary
            : summary[..(MaxDutyNotesLength - 3)] + "...";
        return result;
    }

    public static List<string> ParseSuggestedChemicalsFromNotes(string? notes)
    {
        if (string.IsNullOrWhiteSpace(notes))
        {
            return [];
        }

        var markerIndex = notes.IndexOf(ChemicalMarker, StringComparison.OrdinalIgnoreCase);
        if (markerIndex < 0)
        {
            return [];
        }

        var raw = notes[(markerIndex + ChemicalMarker.Length)..].Trim();
        return raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(item => !string.IsNullOrWhiteSpace(item))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static string ExtractTrendSummaryFromNotes(string? notes)
    {
        if (string.IsNullOrWhiteSpace(notes))
        {
            return string.Empty;
        }

        var markerIndex = notes.IndexOf(ChemicalMarker, StringComparison.OrdinalIgnoreCase);
        return (markerIndex >= 0 ? notes[..markerIndex] : notes).Trim();
    }

    /// <summary>
    /// Khoảng ngày giữa nằm ngoài đoạn [min(start, end), max(start, end)]; 0 nếu nằm trong đoạn.
    /// </summary>
    private static decimal MiddleOvershoot(decimal start, decimal middle, decimal end)
    {
        var low = Math.Min(start, end);
        var high = Math.Max(start, end);
        if (middle > high)
        {
            return middle - high;
        }

        return middle < low ? low - middle : 0m;
    }

    private static void AddUnique(List<string> list, string item)
    {
        if (!list.Contains(item, StringComparer.OrdinalIgnoreCase))
        {
            list.Add(item);
        }
    }
}
