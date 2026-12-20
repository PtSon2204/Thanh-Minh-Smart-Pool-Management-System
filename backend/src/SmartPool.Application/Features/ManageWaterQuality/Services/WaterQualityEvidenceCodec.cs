using System.Text.Json;

namespace SmartPool.Application.Features.ManageWaterQuality.Services;

public static class WaterQualityEvidenceCodec
{
    public const string EvidenceType = "WATER_QUALITY_EVIDENCE";
    public const int MaxEvidenceImages = 5;
    public const int MaxImageUrlLength = 500;
    private const string TitlePrefix = "WATER_QUALITY_EVIDENCE:";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static string BuildTitle(Guid waterQualityLogId) => $"{TitlePrefix}{waterQualityLogId:N}";

    public static bool IsEvidenceType(string? type)
        => string.Equals(type?.Trim(), EvidenceType, StringComparison.OrdinalIgnoreCase);

    public static bool IsValidHttpUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }

        var trimmed = url.Trim();
        if (trimmed.Length > MaxImageUrlLength)
        {
            return false;
        }

        return Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
    }

    public static List<string> NormalizeUrls(IEnumerable<string?>? rawUrls)
    {
        var result = new List<string>();
        if (rawUrls is null)
        {
            return result;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in rawUrls)
        {
            if (!IsValidHttpUrl(raw))
            {
                continue;
            }

            var trimmed = raw!.Trim();
            if (seen.Add(trimmed))
            {
                result.Add(trimmed);
            }

            if (result.Count >= MaxEvidenceImages)
            {
                break;
            }
        }

        return result;
    }

    public static string Serialize(Guid waterQualityLogId, IEnumerable<string?> imageUrls)
    {
        var payload = new WaterQualityEvidencePayload(
            waterQualityLogId,
            NormalizeUrls(imageUrls));

        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    public static bool TryDeserialize(string? content, out Guid waterQualityLogId, out List<string> imageUrls)
    {
        waterQualityLogId = Guid.Empty;
        imageUrls = new List<string>();

        if (string.IsNullOrWhiteSpace(content))
        {
            return false;
        }

        try
        {
            var payload = JsonSerializer.Deserialize<WaterQualityEvidencePayload>(content, JsonOptions);
            if (payload is null || payload.WaterQualityLogId == Guid.Empty)
            {
                return false;
            }

            var urls = NormalizeUrls(payload.ImageUrls);
            if (urls.Count == 0)
            {
                return false;
            }

            waterQualityLogId = payload.WaterQualityLogId;
            imageUrls = urls;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private sealed record WaterQualityEvidencePayload(
        Guid WaterQualityLogId,
        List<string> ImageUrls);
}
