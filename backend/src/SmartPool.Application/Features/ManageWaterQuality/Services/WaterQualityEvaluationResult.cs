namespace SmartPool.Application.Features.ManageWaterQuality.Services;

/// <summary>
/// Giải pháp định lượng hóa chất cần châm một lần theo chỉ số đo.
/// </summary>
public sealed record WaterQualityChemicalDosage(
    string ChemicalName,
    string Purpose,
    decimal TotalAmount,
    string Unit,
    string ApplicationNote);

public sealed class WaterQualityEvaluationResult
{
    public string Status { get; set; } = WaterQualityConstants.StatusNotEvaluated;
    public string Recommendation { get; set; } = string.Empty;
    public string EvaluationVersion { get; set; } = WaterQualityConstants.EvaluationVersion;
    public List<string> Findings { get; set; } = new();
    public List<string> SuggestedChemicals { get; set; } = new();
    public List<WaterQualityChemicalDosage> ChemicalDosages { get; set; } = new();

    public bool ThreeDayTrendDetected { get; set; }
    public string? ThreeDayTrendSummary { get; set; }
    public List<string> TrendFindings { get; set; } = new();
    public List<string> TrendSuggestedChemicals { get; set; } = new();
}
