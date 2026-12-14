namespace SmartPool.Application.Features.ManageWaterQuality.Services;

public static class WaterQualityConstants
{
    public const string EvaluationVersion = "v1.0-standard-vn";

    // Tiêu chuẩn lý tưởng bể bơi (tham chiếu CDC MAHC / APSP-11 & Thông tư 02/2011)
    public const decimal IdealPhMin = 7.20m;
    public const decimal IdealPhMax = 7.80m;
    public const decimal IdealChlorineMin = 1.00m;
    public const decimal IdealChlorineMax = 3.00m;

    // Ngưỡng cảnh báo (Warning thresholds)
    public const decimal WarningPhMin = 6.80m;
    public const decimal WarningPhMax = 8.20m;
    public const decimal WarningChlorineMin = 0.50m;
    public const decimal WarningChlorineMax = 5.00m;

    // Ngưỡng phân tích xu hướng đi xuống 3 ngày gần nhất (tham chiếu CDC MAHC / WHO / PHTA CPO)
    public const int TrendWindowDays = 3;
    public const decimal TrendPhMinCumulativeDelta = 0.20m;
    public const decimal TrendChlorineMinCumulativeDrop = 0.40m;
    public const decimal TrendChlorineLowMargin = 1.40m;
    public const decimal TrendChlorineLowBufferDrop = 0.25m;

    // Ngưỡng độ lệch của ngày giữa so với hai đầu mút (D-2, D) khi phân loại hình dạng xu hướng.
    // Dưới ngưỡng: xu hướng "có dao động"; từ ngưỡng trở lên: "dao động mạnh", chỉ ghi nhận, không kết luận xu hướng.
    // Đây là tham số cảnh báo sớm do nhóm tự chọn, không phải tiêu chuẩn chuyên ngành.
    public const decimal TrendPhFluctuationThreshold = 0.20m;
    public const decimal TrendChlorineFluctuationThreshold = 0.40m;

    // Kích thước & thể tích bể bơi mặc định phục vụ tính liều lượng hóa chất (20m × 10m × 1.2m = 240 m³)
    public const decimal DefaultPoolLengthMeters = 20m;
    public const decimal DefaultPoolWidthMeters = 10m;
    public const decimal DefaultPoolAverageDepthMeters = 1.2m;
    public const decimal DefaultPoolVolumeCubicMeters = DefaultPoolLengthMeters * DefaultPoolWidthMeters * DefaultPoolAverageDepthMeters;

    // Điểm mục tiêu cân bằng khi tính liều lượng hóa chất (tham chiếu PHTA CPO / APSP)
    public const decimal TargetPh = 7.40m;
    public const decimal TargetChlorineMgL = 2.00m;
    public const decimal SafeUpperChlorineTargetMgL = 2.50m;

    // Định mức hóa chất chuẩn trên 1 m³ nước
    public const decimal SodaAshGramsPerM3Per01Ph = 10m;           // ~10 g/m³ tăng 0.1 pH
    public const decimal MuriaticAcidMlPerM3Per01Ph = 4m;          // ~4 mL/m³ (HCl 31%) giảm 0.1 pH
    public const decimal TccaGramsPerM3PerPpm = 1.5m;              // ~1.5 g/m³ (TCCA 90%) tăng 1.0 mg/L Clo
    public const decimal SodiumThiosulfateGramsPerM3PerPpm = 1.3m; // ~1.3 g/m³ giảm 1.0 mg/L Clo
    public const decimal PacGramsPerM3ForCloudy = 5m;              // ~5 g/m³ trợ lắng xử lý nước đục

    // Các trạng thái Status hợp lệ theo Database Check Constraint
    public const string StatusWithinLimits = "WithinLimits";
    public const string StatusWarning = "Warning";
    public const string StatusDanger = "Danger";
    public const string StatusIncomplete = "Incomplete";
    public const string StatusNotEvaluated = "NotEvaluated";
}
