namespace SmartPool.Infrastructure.Cameras;

// Một đồng hồ capture 90 kHz liên tục, kể cả khi publisher kết nối lại hoặc timestamp uint bị wrap.
internal sealed class CameraRtpClock
{
    private const uint ClockRate = 90_000;
    private const uint MaximumSourceDelta = 2 * ClockRate;
    private const uint MinimumFallbackDelta = ClockRate / 120;
    private const uint MaximumFallbackDelta = 10 * ClockRate;

    private uint? previousSourceTimestamp;
    private uint continuousTimestamp;
    private DateTimeOffset? previousObservedAt;

    public void NewSource() => previousSourceTimestamp = null;

    public uint Observe(uint sourceTimestamp, DateTimeOffset observedAt)
    {
        if (!previousObservedAt.HasValue)
        {
            continuousTimestamp = sourceTimestamp;
        }
        else
        {
            var sourceDelta = previousSourceTimestamp.HasValue
                ? unchecked(sourceTimestamp - previousSourceTimestamp.Value)//cho phép wrap-around của uint
                : uint.MaxValue;

            if (sourceDelta == 0 || sourceDelta > MaximumSourceDelta)
            {
                // Khi nguồn reset hoặc nhảy quá xa, dùng thời gian nhận thực tế để tránh làm hỏng timeline.
                sourceDelta = CalculateFallbackDelta(observedAt);
            }

            continuousTimestamp = unchecked(continuousTimestamp + sourceDelta);
        }

        previousSourceTimestamp = sourceTimestamp;
        previousObservedAt = observedAt;
        return continuousTimestamp;
    }

    private uint CalculateFallbackDelta(DateTimeOffset observedAt)
    {
        var elapsedSeconds = (observedAt - previousObservedAt!.Value).TotalSeconds;
        var elapsedTicks = elapsedSeconds * ClockRate;
        return (uint)Math.Clamp(elapsedTicks, MinimumFallbackDelta, MaximumFallbackDelta);
    }
}
