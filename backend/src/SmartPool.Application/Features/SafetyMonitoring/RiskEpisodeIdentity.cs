using System.Security.Cryptography;
using System.Text;

namespace SmartPool.Application.Features.SafetyMonitoring;

public static class RiskEpisodeIdentity
{
    public static string Prefix(Guid cameraId, string trackId, string episode)
    {
        var identity = $"{cameraId}:{trackId}:{episode}";
        return Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))
            .TrimEnd('=').Replace('/', '_').Replace('+', '-') + ":";
    }
}
