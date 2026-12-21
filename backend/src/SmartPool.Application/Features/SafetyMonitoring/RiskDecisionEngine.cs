namespace SmartPool.Application.Features.SafetyMonitoring;

// One engine per camera; timestamps are source timestamps, never inference duration.
public sealed class RiskDecisionEngine(RiskOptions options)
{
    // Temporal state belongs to one track; observation gaps never imply recovery.
    private sealed class State
    {
        public Queue<(double Time, bool Drowning)> Window { get; } = new();//lưu lịch sử quan sát hợp lệ
        public string Episode { get; set; } = Guid.NewGuid().ToString("N");
        public string Severity { get; set; } = NormalSeverity;
        public double Last { get; set; } = double.NegativeInfinity;
        public double? CriticalSince { get; set; }
        public double? RecoverySince { get; set; }
        public double CooldownUntil { get; set; }
    }
    private const double TrackRetentionSeconds = 120;
    private const int MaxTrackedStates = 4096;
    private const int EvictionBatchSize = 1024;
    private const string NormalSeverity = "NORMAL";
    private const string WarningSeverity = "WARNING";
    private const string CriticalSeverity = "CRITICAL";
    private readonly Dictionary<string, State> states = new();

    // Display continuity only: skipped low-confidence/missing observations do not
    // resolve a latched risk. These IDs must never be persisted as new observations.
    public IReadOnlyList<string> ActiveTrackIds() => states
        .Where(entry => entry.Value.Severity != NormalSeverity)
        .Select(entry => entry.Key)
        .ToArray();

    public IReadOnlyList<RiskDecision> Observe(double timestamp, IEnumerable<TrackedDetection> detections)
    {
        if (!double.IsFinite(timestamp)) throw new ArgumentOutOfRangeException(nameof(timestamp));
        // One coherent threshold version for this entire observation, shared
        // safely with CopyFrom without resetting the track's temporal state.
        var thresholds = options.Clone();
        // Absence never emits NORMAL or resolves an alert.
        foreach (var key in states.Where(x => timestamp - x.Value.Last > TrackRetentionSeconds).Select(x => x.Key).ToArray()) states.Remove(key);
        var decisions = new List<RiskDecision>();
        var uniqueDetections = detections.GroupBy(x => x.TrackId).Select(x => x.MaxBy(d => d.Confidence)!);
        foreach (var detection in uniqueDetections)
        {
            if (!IsValidObservation(detection, thresholds)) continue;
            var state = GetOrCreateState(detection.TrackId);
            if (!AppendObservation(state, detection, timestamp, thresholds)) continue;
            var ratio = state.Window.Count(x => x.Drowning) / (double)state.Window.Count;
            // Configured ratios and source-time hold durations govern escalation.
            // Resetting the hold timer never downgrades an existing critical risk.
            UpdateEscalationState(state, ratio, timestamp, thresholds);
            UpdateRecoveryState(state, ratio, timestamp, thresholds);
            if (state.Severity != NormalSeverity)
            {
                decisions.Add(new(detection.TrackId, state.Episode, state.Severity, ratio, timestamp, detection.Box));
            }
        }
        return decisions;
    }

    private State GetOrCreateState(string trackId)
    {
        if (states.TryGetValue(trackId, out var state)) return state;
        // Memory eviction never resolves a persisted alert.
        if (states.Count >= MaxTrackedStates)
        {
            var oldest = states.OrderBy(x => x.Value.Last).Take(EvictionBatchSize).Select(x => x.Key).ToArray();
            foreach (var key in oldest) states.Remove(key);
        }
        states[trackId] = state = new State();
        return state;
    }

    private static bool IsValidObservation(TrackedDetection detection, RiskOptions thresholds) =>
        !(detection.Class is not ("normal" or "drowning") || !double.IsFinite(detection.Confidence)
          || detection.Confidence < thresholds.ConfidenceThreshold || detection.Confidence > 1
          || detection.Box.Length != 4 || detection.Box.Any(x => !double.IsFinite(x) || x < 0 || x > 1)
          || detection.Box[2] <= detection.Box[0] || detection.Box[3] <= detection.Box[1]
          || string.IsNullOrWhiteSpace(detection.TrackId));

    private static bool AppendObservation(State state, TrackedDetection detection, double timestamp, RiskOptions thresholds)
    {
        if (timestamp <= state.Last) return false;
        if (timestamp - state.Last > thresholds.MaxObservationGapSeconds)
        {
            state.Window.Clear();
            state.CriticalSince = null;
            state.RecoverySince = null;
            // A gap resets evidence timers, never severity or episode identity.
        }
        state.Last = timestamp;
        state.Window.Enqueue((timestamp, detection.Class == "drowning"));
        while (state.Window.Count > 0 && timestamp - state.Window.Peek().Time > thresholds.WindowSeconds)
            state.Window.Dequeue();
        return state.Window.Count >= thresholds.MinObservations;
    }

    private static void UpdateRecoveryState(State state, double ratio, double timestamp, RiskOptions thresholds)
    {
        // Only sustained valid observations confirm recovery; missing frames do not.
        if (ratio <= thresholds.RecoveryRatio)
        {
            state.RecoverySince ??= timestamp;
            if (timestamp - state.RecoverySince >= thresholds.RecoveryHoldSeconds && state.Severity != NormalSeverity)
            {
                state.Severity = NormalSeverity;
                state.Episode = Guid.NewGuid().ToString("N");
                state.CooldownUntil = timestamp + thresholds.CooldownSeconds;
                state.CriticalSince = null;
            }
        }
        else state.RecoverySince = null;
    }

    private static void UpdateEscalationState(State state, double ratio, double timestamp, RiskOptions thresholds)
    {
        if (ratio >= thresholds.WarningRatio && timestamp >= state.CooldownUntil && state.Severity == NormalSeverity)
        {
            state.Severity = WarningSeverity;
        }

        if (ratio < thresholds.CriticalRatio || timestamp < state.CooldownUntil)
        {
            state.CriticalSince = null;
            return;
        }

        state.CriticalSince ??= timestamp;
        if (timestamp - state.CriticalSince >= thresholds.CriticalHoldSeconds)
        {
            state.Severity = CriticalSeverity;
        }
    }
}
