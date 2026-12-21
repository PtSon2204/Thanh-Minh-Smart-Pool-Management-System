using SmartPool.Domain.Entities;

namespace SmartPool.Application.Features.SafetyMonitoring;

// Mirrors the live popup: keep it while its track is measured, cancel when
// its risk clears, and allow ten seconds without evidence before expiring.
public sealed class AlertExpiryTracker
{
    public static readonly TimeSpan FallbackLifetime = TimeSpan.FromSeconds(10);
    private readonly Dictionary<Guid, DateTime> lastSeen = new();
    private readonly Dictionary<Guid, DateTime> lastObserved = new();

    public bool HasExpired(Warning warning, CameraAnalysisDto frame, DateTime now)
    {
        var evidenceAt = lastSeen.GetValueOrDefault(warning.Id, warning.CreatedAt);
        if (warning.WarningTime > evidenceAt) evidenceAt = warning.WarningTime;
        if (frame.State == "Connected" && frame.CameraId == warning.CamId
            && frame.ObservedAt is { } observed && observed.UtcDateTime >= warning.WarningTime
            && observed.UtcDateTime <= now && now - observed.UtcDateTime < TimeSpan.FromSeconds(6)
            // Timestamp identifies the ordering of camera observations. Replays
            // (including conflicting data at an equal timestamp) cannot replace
            // the first accepted observation or renew the fallback deadline.
            && (!lastObserved.TryGetValue(warning.Id, out var accepted) || observed.UtcDateTime > accepted))
        {
            lastObserved[warning.Id] = observed.UtcDateTime;
            var active = frame.ActiveRiskTrackIds ?? [];
            var current = frame.DisplayRisks ?? frame.Risks;
            var own = current.Where(x => x.TrackId == warning.TrackId).ToArray();
            if (own.Any(x => warning.RiskEpisode?.StartsWith(
                RiskEpisodeIdentity.Prefix(warning.CamId!.Value, x.TrackId, x.Episode), StringComparison.Ordinal) == true))
                evidenceAt = observed.UtcDateTime > evidenceAt ? observed.UtcDateTime : evidenceAt;
            // A new episode reusing this track cannot keep the old alert alive.
            else if (own.Length > 0 || warning.TrackId is null || !active.Contains(warning.TrackId)) return true;
        }
        lastSeen[warning.Id] = evidenceAt;
        return now - evidenceAt >= FallbackLifetime;
    }

    public void Retain(IReadOnlySet<Guid> pending)
    {
        foreach (var id in lastSeen.Keys.Where(id => !pending.Contains(id)).ToArray()) lastSeen.Remove(id);
        foreach (var id in lastObserved.Keys.Where(id => !pending.Contains(id)).ToArray()) lastObserved.Remove(id);
    }
}
