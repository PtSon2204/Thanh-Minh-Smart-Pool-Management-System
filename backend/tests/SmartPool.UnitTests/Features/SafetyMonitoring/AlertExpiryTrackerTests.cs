using SmartPool.Application.Features.SafetyMonitoring;
using SmartPool.Domain.Entities;

namespace SmartPool.UnitTests.Features.SafetyMonitoring;

public sealed class AlertExpiryTrackerTests
{
    private readonly DateTime now = new(2026, 12, 10, 7, 0, 0, DateTimeKind.Utc);
    private readonly Guid camera = Guid.NewGuid();
    private Warning Warning() => new() { Id = Guid.NewGuid(), CamId = camera, TrackId = "track",
        RiskEpisode = RiskEpisodeIdentity.Prefix(camera, "track", "episode") + "alert",
        WarningTime = now.AddSeconds(-30), CreatedAt = now.AddSeconds(-30) };
    private CameraAnalysisDto Frame(DateTime time, string? track = null) => new("Connected", "frame",
        new DateTimeOffset(time), new DateTimeOffset(time), [])
    {
        CameraId = camera,
        DisplayRisks = track is null ? [] : [new(track, "episode", "WARNING", .9, 1, [.1, .1, .9, .9])]
    };

    [Fact(DisplayName = "MSA-AL-UT-024-01 | CurrentRisk_KeepsOldAlertOpen_ThenExpiresAfterTenSecondsWithoutEvidence")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "MSA-AL-UT-024-01")]
    public void CurrentRisk_KeepsOldAlertOpen_ThenExpiresAfterTenSecondsWithoutEvidence()
    {
        var tracker = new AlertExpiryTracker();
        var warning = Warning();
        Assert.False(tracker.HasExpired(warning, Frame(now, "track"), now));
        var offline = Frame(now) with { State = "Offline" };
        Assert.False(tracker.HasExpired(warning, offline, now.AddSeconds(9.999)));
        Assert.True(tracker.HasExpired(warning, offline, now.AddSeconds(10)));
    }

    [Fact(DisplayName = "MSA-AL-UT-025-01 | AllRisksClear_ExpiresImmediatelyEvenForRecentAlert")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "MSA-AL-UT-025-01")]
    public void AllRisksClear_ExpiresImmediatelyEvenForRecentAlert()
    {
        var warning = Warning();
        warning.CreatedAt = warning.WarningTime = now;
        Assert.True(new AlertExpiryTracker().HasExpired(warning, Frame(now), now));
    }

    [Theory]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [InlineData("MSA-AL-UT-026-01", "stale")]
    [InlineData("MSA-AL-UT-026-02", "other-camera")]
    [InlineData("MSA-AL-UT-026-03", "older-than-alert")]
    public void UnrelatedOrOldClearFrame_DoesNotCancelRecentAlert(string testCaseId, string kind)
    {
        _ = testCaseId;
        var warning = Warning();
        warning.CreatedAt = warning.WarningTime = now.AddSeconds(-1);
        var frame = kind switch
        {
            "stale" => Frame(now.AddSeconds(-7)),
            "other-camera" => Frame(now) with { CameraId = Guid.NewGuid() },
            _ => Frame(now.AddSeconds(-2))
        };
        Assert.False(new AlertExpiryTracker().HasExpired(warning, frame, now));
    }

    [Fact(DisplayName = "MSA-AL-UT-027-01 | AnotherTrack_DoesNotKeepExpiredAlertOpen")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "MSA-AL-UT-027-01")]
    public void AnotherTrack_DoesNotKeepExpiredAlertOpen()
    {
        Assert.True(new AlertExpiryTracker().HasExpired(Warning(), Frame(now, "other"), now));
    }

    [Fact(DisplayName = "MSA-AL-UT-028-01 | LatchedTrackWithoutDetection_DoesNotKeepExpiredAlertOpen")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "MSA-AL-UT-028-01")]
    public void LatchedTrackWithoutDetection_DoesNotKeepExpiredAlertOpen()
    {
        var frame = Frame(now) with { ActiveRiskTrackIds = ["track"] };
        Assert.True(new AlertExpiryTracker().HasExpired(Warning(), frame, now));
    }

    [Fact(DisplayName = "MSA-AL-UT-029-01 | SameTrackInNewEpisode_CancelsOldAlertImmediately")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "MSA-AL-UT-029-01")]
    public void SameTrackInNewEpisode_CancelsOldAlertImmediately()
    {
        var warning = Warning();
        warning.CreatedAt = warning.WarningTime = now;
        var frame = Frame(now, "track") with
        {
            DisplayRisks = [new("track", "new-episode", "WARNING", .9, 1, [.1, .1, .9, .9])]
        };
        Assert.True(new AlertExpiryTracker().HasExpired(warning, frame, now));
    }

    [Fact(DisplayName = "MSA-AL-UT-030-01 | OwnRiskEndsWhileOtherTrackContinues_CancelsImmediately")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "MSA-AL-UT-030-01")]
    public void OwnRiskEndsWhileOtherTrackContinues_CancelsImmediately()
    {
        var warning = Warning();
        warning.CreatedAt = warning.WarningTime = now;
        Assert.True(new AlertExpiryTracker().HasExpired(warning, Frame(now, "other"), now));
    }

    [Fact(DisplayName = "MSA-AL-UT-031-01 | RepeatedCurrentEvidence_RenewsFallbackFromLastObservation")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "MSA-AL-UT-031-01")]
    public void RepeatedCurrentEvidence_RenewsFallbackFromLastObservation()
    {
        var tracker = new AlertExpiryTracker();
        var warning = Warning();
        Assert.False(tracker.HasExpired(warning, Frame(now, "track"), now));
        Assert.False(tracker.HasExpired(warning, Frame(now.AddSeconds(9), "track"), now.AddSeconds(9)));
        var offline = Frame(now) with { State = "Offline" };
        Assert.False(tracker.HasExpired(warning, offline, now.AddSeconds(18.999)));
        Assert.True(tracker.HasExpired(warning, offline, now.AddSeconds(19)));
    }

    [Fact(DisplayName = "SC64-UT-EXP-001 | OlderClearFrameAfterNewerRisk_DoesNotCancelCurrentRisk")]
    [Trait("SafetyScope", "true"), Trait("TestLevel", "Unit"), Trait("TestCaseId", "SC64-UT-EXP-001"), Trait("UseCase", "SC-64")]
    [Trait("KnownDefect", "SAFETY-EXP-001")]
    public void OlderClearFrameAfterNewerRisk_DoesNotCancelCurrentRisk()
    {
        var tracker = new AlertExpiryTracker();
        var warning = Warning();
        Assert.False(tracker.HasExpired(warning, Frame(now, "track"), now));
        // A delayed clear frame predates the already accepted current risk.
        Assert.False(tracker.HasExpired(warning, Frame(now.AddSeconds(-1)), now));
    }

    [Theory]
    [Trait("SafetyScope", "true"), Trait("TestLevel", "Unit"), Trait("UseCase", "SC-64")]
    [InlineData("SC64-UT-EXP-002", "older-risk")]
    [InlineData("SC64-UT-EXP-003", "duplicate-risk")]
    [InlineData("SC64-UT-EXP-004", "equal-clear")]
    [InlineData("SC64-UT-EXP-005", "equal-new-episode")]
    public void ReplayedObservation_FirstAcceptedTimestampWins_AndFallbackIsNotRenewed(string testCaseId, string kind)
    {
        _ = testCaseId;
        var tracker = new AlertExpiryTracker();
        var warning = Warning();
        Assert.False(tracker.HasExpired(warning, Frame(now, "track"), now));
        var replay = kind switch
        {
            "older-risk" => Frame(now.AddSeconds(-1), "track"),
            "equal-clear" => Frame(now),
            "equal-new-episode" => Frame(now, "track") with
            { DisplayRisks = [new("track", "new-episode", "WARNING", .9, 1, [.1, .1, .9, .9])] },
            _ => Frame(now, "track")
        };
        Assert.False(tracker.HasExpired(warning, replay, now.AddSeconds(2)));
        var unavailable = Frame(now) with { State = "Offline" };
        Assert.False(tracker.HasExpired(warning, unavailable, now.AddSeconds(9.999)));
        Assert.True(tracker.HasExpired(warning, unavailable, now.AddSeconds(10)));
    }

    [Fact(DisplayName = "SC64-UT-EXP-006 | NewerClearAfterAcceptedRisk_ExpiresImmediately")]
    [Trait("SafetyScope", "true"), Trait("TestLevel", "Unit"), Trait("TestCaseId", "SC64-UT-EXP-006"), Trait("UseCase", "SC-64")]
    public void NewerClearAfterAcceptedRisk_ExpiresImmediately()
    {
        var tracker = new AlertExpiryTracker();
        var warning = Warning();
        Assert.False(tracker.HasExpired(warning, Frame(now, "track"), now));
        Assert.True(tracker.HasExpired(warning, Frame(now.AddSeconds(1)), now.AddSeconds(1)));
    }

    [Fact(DisplayName = "SC64-UT-EXP-007 | OlderRiskAfterNewerLatchedObservation_CannotRenewFallback")]
    [Trait("SafetyScope", "true"), Trait("TestLevel", "Unit"), Trait("TestCaseId", "SC64-UT-EXP-007"), Trait("UseCase", "SC-64")]
    public void OlderRiskAfterNewerLatchedObservation_CannotRenewFallback()
    {
        var tracker = new AlertExpiryTracker();
        var warning = Warning();
        Assert.False(tracker.HasExpired(warning, Frame(now, "track"), now));
        Assert.False(tracker.HasExpired(warning, Frame(now.AddSeconds(2)) with { ActiveRiskTrackIds = ["track"] }, now.AddSeconds(2)));
        Assert.False(tracker.HasExpired(warning, Frame(now.AddSeconds(1), "track"), now.AddSeconds(3)));
        Assert.True(tracker.HasExpired(warning, Frame(now) with { State = "Offline" }, now.AddSeconds(10)));
    }

    [Fact(DisplayName = "SC64-UT-EXP-008 | ReconnectedCamera_NewSessionEpisodeWithReusedTrack_CancelsPreviousAlert")]
    [Trait("SafetyScope", "true"), Trait("TestLevel", "Unit"), Trait("TestCaseId", "SC64-UT-EXP-008"), Trait("UseCase", "SC-64")]
    public void ReconnectedCamera_NewSessionEpisodeWithReusedTrack_CancelsPreviousAlert()
    {
        var tracker = new AlertExpiryTracker();
        var warning = Warning();
        Assert.False(tracker.HasExpired(warning, Frame(now, "track") with { TrackingSession = "session-1" }, now));
        Assert.False(tracker.HasExpired(warning, Frame(now) with { State = "CameraOffline" }, now.AddSeconds(1)));
        var reconnected = Frame(now.AddSeconds(2), "track") with
        { TrackingSession = "session-2", DisplayRisks = [new("track", "session-2:episode", "WARNING", .9, 1, [.1, .1, .9, .9])] };
        Assert.True(tracker.HasExpired(warning, reconnected, now.AddSeconds(2)));
    }

    [Fact(DisplayName = "MSA-AL-UT-032-01 | StaleEvidenceOrFutureFrame_DoesNotRenewFallback")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "MSA-AL-UT-032-01")]
    public void StaleEvidenceOrFutureFrame_DoesNotRenewFallback()
    {
        var tracker = new AlertExpiryTracker();
        var warning = Warning();
        Assert.False(tracker.HasExpired(warning, Frame(now, "track"), now));
        Assert.True(tracker.HasExpired(warning, Frame(now, "track"), now.AddSeconds(10)));
        Assert.True(tracker.HasExpired(warning, Frame(now.AddSeconds(11), "track"), now.AddSeconds(10)));
    }
}
