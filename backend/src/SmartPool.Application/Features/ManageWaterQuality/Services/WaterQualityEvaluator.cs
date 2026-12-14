using System.Globalization;
using System.Text;

namespace SmartPool.Application.Features.ManageWaterQuality.Services;

public sealed class WaterQualityEvaluator : IWaterQualityEvaluator
{
    public WaterQualityEvaluationResult Evaluate(decimal phValue, decimal freeChlorineMgL, bool? isWaterClear) =>
        EvaluateForPoolVolume(phValue, freeChlorineMgL, isWaterClear, WaterQualityConstants.DefaultPoolVolumeCubicMeters);

    /// <summary>
    /// Đánh giá chỉ số chất lượng nước và tính liều lượng hóa chất ước tính theo thể tích bể (m³).
    /// </summary>
    public static WaterQualityEvaluationResult EvaluateForPoolVolume(
        decimal phValue,
        decimal freeChlorineMgL,
        bool? isWaterClear,
        decimal poolVolumeM3 = WaterQualityConstants.DefaultPoolVolumeCubicMeters)
    {
        var result = new WaterQualityEvaluationResult
        {
            EvaluationVersion = WaterQualityConstants.EvaluationVersion
        };

        var isPhOutOfLimits = phValue < WaterQualityConstants.IdealPhMin || phValue > WaterQualityConstants.IdealPhMax;
        var isChlorineOutOfLimits = freeChlorineMgL < WaterQualityConstants.IdealChlorineMin || freeChlorineMgL > WaterQualityConstants.IdealChlorineMax;
        var isCloudy = isWaterClear == false;

        // Chỉ chia 2 mức thống nhất: Trong khoảng an toàn (WithinLimits) hoặc Ngoài khoảng an toàn (Danger -> báo thẳng Admin)
        result.Status = (isPhOutOfLimits || isChlorineOutOfLimits || isCloudy)
            ? WaterQualityConstants.StatusDanger
            : WaterQualityConstants.StatusWithinLimits;

        var recommendationSb = new StringBuilder();
        if (result.Status != WaterQualityConstants.StatusWithinLimits)
        {
            recommendationSb.Append("CẢNH BÁO VƯỢT NGƯỠNG: ");
        }

        EvaluatePh(phValue, poolVolumeM3, result, recommendationSb);
        EvaluateChlorine(freeChlorineMgL, poolVolumeM3, result, recommendationSb);
        EvaluateClarity(isCloudy, poolVolumeM3, result, recommendationSb);

        if (result.Status == WaterQualityConstants.StatusWithinLimits)
        {
            recommendationSb.Append($"Chất lượng nước đạt chuẩn (pH: {phValue:F2}, Clo: {freeChlorineMgL:F2} mg/L). Duy trì lọc tuần hoàn và đo định kỳ.");
        }
        else if (result.ChemicalDosages.Count > 0)
        {
            recommendationSb.Append("Chạy lọc tuần hoàn 30–60 phút rồi đo kiểm tra lại.");
        }

        var fullRec = recommendationSb.ToString().Trim();
        result.Recommendation = fullRec.Length <= 490 ? fullRec : fullRec[..487] + "...";
        return result;
    }

    private static void EvaluatePh(
        decimal phValue,
        decimal poolVolumeM3,
        WaterQualityEvaluationResult result,
        StringBuilder recommendationSb)
    {
        if (phValue < WaterQualityConstants.IdealPhMin)
        {
            var deltaPh = WaterQualityConstants.TargetPh - phValue;
            var totalGrams = Math.Round(
                poolVolumeM3 * (deltaPh / 0.1m) * WaterQualityConstants.SodaAshGramsPerM3Per01Ph,
                0,
                MidpointRounding.AwayFromZero);
            AddDosage(
                result,
                "Soda Ash (Na2CO3)",
                $"Nâng pH từ {phValue:F2} lên {WaterQualityConstants.TargetPh:F2} (+{deltaPh:F2})",
                totalGrams,
                "g",
                "Hòa tan hoàn toàn vào xô nước sạch rồi rải đều quanh bể, chạy lọc 30–60 phút (không trộn chung với axit).");

            result.Findings.Add($"pH thấp ({phValue:F2})");
            recommendationSb.Append(
                $"Châm {FormatQuantity(totalGrams, "g")} Soda Ash (Na2CO3) để nâng pH lên {WaterQualityConstants.TargetPh:F2}. ");
        }
        else if (phValue > WaterQualityConstants.IdealPhMax)
        {
            var deltaPh = phValue - WaterQualityConstants.TargetPh;
            var totalMl = Math.Round(
                poolVolumeM3 * (deltaPh / 0.1m) * WaterQualityConstants.MuriaticAcidMlPerM3Per01Ph,
                0,
                MidpointRounding.AwayFromZero);
            AddDosage(
                result,
                "Axit Muriatic (HCl) / Sodium Bisulfate",
                $"Hạ pH từ {phValue:F2} về {WaterQualityConstants.TargetPh:F2} (-{deltaPh:F2})",
                totalMl,
                "mL",
                "Pha loãng axit vào xô nước sạch (không đổ nước vào axit), rải đều vùng nước sâu và chạy lọc 30–60 phút (tuyệt đối không trộn với Clo TCCA).");

            result.Findings.Add($"pH cao ({phValue:F2})");
            recommendationSb.Append(
                $"Châm {FormatQuantity(totalMl, "mL")} Axit Muriatic (HCl) (pha loãng) để hạ pH về {WaterQualityConstants.TargetPh:F2}. ");
        }
    }

    private static void EvaluateChlorine(
        decimal freeChlorineMgL,
        decimal poolVolumeM3,
        WaterQualityEvaluationResult result,
        StringBuilder recommendationSb)
    {
        if (freeChlorineMgL < WaterQualityConstants.IdealChlorineMin)
        {
            var deltaCl = WaterQualityConstants.TargetChlorineMgL - freeChlorineMgL;
            var totalGrams = Math.Round(
                poolVolumeM3 * deltaCl * WaterQualityConstants.TccaGramsPerM3PerPpm,
                0,
                MidpointRounding.AwayFromZero);
            AddDosage(
                result,
                "Clo (TCCA / Calcium Hypochlorite)",
                $"Bù Clo tự do từ {freeChlorineMgL:F2} lên {WaterQualityConstants.TargetChlorineMgL:F2} mg/L (+{deltaCl:F2})",
                totalGrams,
                "g",
                "Hòa tan hoàn toàn trước khi rải đều quanh bể (hoặc bỏ skimmer khi bơm lọc chạy); cách biệt tối thiểu 30 phút nếu có dùng axit hạ pH.");

            result.Findings.Add($"Clo tự do thấp ({freeChlorineMgL:F2} mg/L)");
            recommendationSb.Append(
                $"Châm {FormatQuantity(totalGrams, "g")} Clo TCCA 90% để bù Clo lên {WaterQualityConstants.TargetChlorineMgL:F2} mg/L. ");
        }
        else if (freeChlorineMgL > WaterQualityConstants.WarningChlorineMax)
        {
            var deltaCl = freeChlorineMgL - WaterQualityConstants.SafeUpperChlorineTargetMgL;
            var totalGrams = Math.Round(
                poolVolumeM3 * deltaCl * WaterQualityConstants.SodiumThiosulfateGramsPerM3PerPpm,
                0,
                MidpointRounding.AwayFromZero);
            AddDosage(
                result,
                "Sodium Thiosulfate (trung hòa clo)",
                $"Hạ Clo dư từ {freeChlorineMgL:F2} về {WaterQualityConstants.SafeUpperChlorineTargetMgL:F2} mg/L (-{deltaCl:F2})",
                totalGrams,
                "g",
                "Tạm dừng bơi và tắt bộ châm Clo; hòa tan toàn bộ lượng trên rải đều quanh bể, chạy lọc và sục khí rồi đo lại sau 30 phút.");

            result.Findings.Add($"Clo tự do cao ({freeChlorineMgL:F2} mg/L)");
            recommendationSb.Append(
                $"Tạm dừng bơi, tắt châm clo, sục khí và châm {FormatQuantity(totalGrams, "g")} Sodium Thiosulfate để hạ Clo. ");
        }
        else if (freeChlorineMgL > WaterQualityConstants.IdealChlorineMax)
        {
            result.Findings.Add($"Clo tự do cao ({freeChlorineMgL:F2} mg/L)");
            recommendationSb.Append("Giảm liều châm clo, bật sục khí để clo tự phân giải về 1.00–3.00 mg/L. ");
        }
    }

    private static void EvaluateClarity(
        bool isCloudy,
        decimal poolVolumeM3,
        WaterQualityEvaluationResult result,
        StringBuilder recommendationSb)
    {
        if (!isCloudy) return;

        var totalGrams = Math.Round(
            poolVolumeM3 * WaterQualityConstants.PacGramsPerM3ForCloudy,
            0,
            MidpointRounding.AwayFromZero);
        AddDosage(
            result,
            "Trợ lắng PAC / Phèn nhôm",
            "Kết tụ cặn lơ lửng, làm trong nước bể",
            totalGrams,
            "g",
            "Rửa ngược bình lọc cát (backwash) trước, hòa tan toàn bộ PAC rải đều mặt bể và chạy lọc 1–2h; để lắng cặn rồi hút bỏ đáy.");

        result.Findings.Add("Nước bị đục / cặn lơ lửng");
        recommendationSb.Append(
            $"Nước bị đục: rửa ngược lọc (backwash), châm {FormatQuantity(totalGrams, "g")} trợ lắng PAC & hút cặn. ");
    }

    private static void AddDosage(
        WaterQualityEvaluationResult result,
        string chemicalName,
        string purpose,
        decimal totalAmount,
        string unit,
        string applicationNote)
    {
        result.SuggestedChemicals.Add(chemicalName);
        result.ChemicalDosages.Add(new WaterQualityChemicalDosage(
            chemicalName,
            purpose,
            totalAmount,
            unit,
            applicationNote));
    }

    /// <summary>
    /// Định dạng số lượng hóa chất kèm quy đổi sang kg/L khi >= 1,000 g hoặc 1,000 mL.
    /// </summary>
    public static string FormatQuantity(decimal amount, string unit)
    {
        var rounded = decimal.ToInt64(Math.Round(amount, 0, MidpointRounding.AwayFromZero));
        var formatted = rounded.ToString("#,##0", CultureInfo.InvariantCulture);
        if (rounded >= 1000)
        {
            var largerUnit = unit == "mL" ? "L" : "kg";
            var converted = (amount / 1000m).ToString("0.##", CultureInfo.InvariantCulture);
            return $"{formatted} {unit} ({converted} {largerUnit})";
        }

        return $"{formatted} {unit}";
    }
}
