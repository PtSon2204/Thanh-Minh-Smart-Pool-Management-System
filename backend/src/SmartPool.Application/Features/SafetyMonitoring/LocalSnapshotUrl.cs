namespace SmartPool.Application.Features.SafetyMonitoring;

public static class LocalSnapshotUrl
{
    // Cloudinary public_id is the immutable snapshot asset ID, not the alert ID.
    public static bool IsArchivedAsset(string? url, Guid assetId) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
        && Guid.TryParse(Path.GetFileNameWithoutExtension(uri.AbsolutePath), out var archived) && archived == assetId;

    public static string For(Guid alertId, Guid assetId) => $"/api/alerts/{alertId:D}/snapshots/{assetId:D}";

    public static bool IsValid(string? url)
    {
        var parts = url?.Split('/');
        return parts is { Length: 6 } && parts[0] == "" && parts[1] == "api" && parts[2] == "alerts"
            && Guid.TryParseExact(parts[3], "D", out var alert) && parts[4] == "snapshots"
            && Guid.TryParseExact(parts[5], "D", out var asset) && url == For(alert, asset);
    }
}
