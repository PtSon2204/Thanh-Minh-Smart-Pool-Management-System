using SmartPool.Application.Features.SafetyMonitoring;

namespace SmartPool.Infrastructure.SafetyMonitoring;

// Durable state: first publish the local image, then archive it remotely.
public sealed record PendingAlertSnapshot(Guid Id, RecordRiskCommand Command, int Attempts = 0,
    DateTimeOffset NextAttemptAt = default, bool AlertRecorded = false, string? UploadedUrl = null)
{
    public PendingAlertSnapshot Defer(DateTimeOffset now)
    {
        var nextAttempt = Attempts + 1;
        var delaySeconds = Math.Min(60, Math.Pow(2, Math.Min(6, nextAttempt)));
        return this with { Attempts = Math.Min(30, nextAttempt), NextAttemptAt = now.AddSeconds(delaySeconds) };
    }
}
