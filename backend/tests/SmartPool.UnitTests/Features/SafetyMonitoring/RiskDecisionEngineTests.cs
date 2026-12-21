using SmartPool.Application.Features.SafetyMonitoring;

namespace SmartPool.UnitTests.Features.SafetyMonitoring;

public sealed class RiskDecisionEngineTests
{
    private static TrackedDetection Detection(string label = "drowning", double confidence = .9, string track = "1") =>
        new(track, label, confidence, [.1, .1, .3, .5]);

    [Fact(DisplayName = "RISK-UT-010-01 | ActiveTrackIds_KeepSkippedObservationsDistinctFromConfirmedRecovery")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "RISK-UT-010-01")]
    public void ActiveTrackIds_KeepSkippedObservationsDistinctFromConfirmedRecovery()
    {
        var engine = new RiskDecisionEngine(new() { WindowSeconds = 1, MinObservations = 2, CriticalHoldSeconds = .2, RecoveryHoldSeconds = .3 });
        Assert.Empty(engine.ActiveTrackIds());
        engine.Observe(0, [Detection()]);
        engine.Observe(.1, [Detection()]);
        Assert.Equal("CRITICAL", Assert.Single(engine.Observe(.4, [Detection()])).Severity);
        Assert.Empty(engine.Observe(.5, [Detection(confidence: .4)]));
        Assert.Equal(new[] { "1" }, engine.ActiveTrackIds());
        Assert.Empty(engine.Observe(.6, []));
        Assert.Equal(new[] { "1" }, engine.ActiveTrackIds());
        engine.Observe(1.6, [Detection("normal")]);
        engine.Observe(1.7, [Detection("normal")]);
        Assert.Empty(engine.Observe(2.1, [Detection("normal")]));
        Assert.Empty(engine.ActiveTrackIds());
    }

    [Fact(DisplayName = "RISK-UT-011-01 | Observe_SingleDrowningFrame_DoesNotTrigger")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "RISK-UT-011-01")]
    public void Observe_SingleDrowningFrame_DoesNotTrigger()
    {
        var engine = new RiskDecisionEngine(new());
        Assert.Empty(engine.Observe(0, [Detection()]));
    }

    [Fact(DisplayName = "RISK-UT-012-01 | Observe_SustainedLowConfidence_DoesNotTrigger")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "RISK-UT-012-01")]
    public void Observe_SustainedLowConfidence_DoesNotTrigger()
    {
        var engine = new RiskDecisionEngine(new());
        for (var t = 1; t < 15; t++)
            Assert.Empty(engine.Observe(t, [Detection(confidence: .59)]));
        Assert.Empty(engine.Observe(15, []));
    }

    [Fact(DisplayName = "RISK-UT-013-01 | SustainedRisk_EscalatesWithinSameEpisode_AfterHold")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "RISK-UT-013-01")]
    public void SustainedRisk_EscalatesWithinSameEpisode_AfterHold()
    {
        var engine = new RiskDecisionEngine(new());
        engine.Observe(0, [Detection()]);
        engine.Observe(1, [Detection()]);
        var warning = Assert.Single(engine.Observe(2, [Detection()]));
        Assert.Equal("WARNING", warning.Severity);
        Assert.Equal("WARNING", Assert.Single(engine.Observe(3, [Detection()])).Severity);
        Assert.Equal("WARNING", Assert.Single(engine.Observe(4, [Detection()])).Severity);
        var critical = Assert.Single(engine.Observe(5, [Detection()]));
        Assert.Equal("CRITICAL", critical.Severity);
        Assert.Equal(warning.Episode, critical.Episode);
        Assert.Equal("CRITICAL", Assert.Single(engine.Observe(6, [Detection("normal")])).Severity);
    }

    [Fact(DisplayName = "RISK-UT-014-01 | Critical_RemainsLatchedInWarningBand_AndAfterShortObservationGap")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "RISK-UT-014-01")]
    public void Critical_RemainsLatchedInWarningBand_AndAfterShortObservationGap()
    {
        var engine = new RiskDecisionEngine(new());
        RiskDecision? critical = null;
        for (var t = 0; t <= 5; t++)
            critical = engine.Observe(t, [Detection()]).SingleOrDefault() ?? critical;
        Assert.Equal("CRITICAL", critical!.Severity);
        for (var t = 6; t <= 40; t++)
        {
            var result = Assert.Single(engine.Observe(t, [Detection(t % 2 == 0 ? "normal" : "drowning")]));
            Assert.Equal("CRITICAL", result.Severity);
            Assert.Equal(critical.Episode, result.Episode);
        }

        Assert.Empty(engine.Observe(41, []));
        Assert.Empty(engine.Observe(45, [Detection()]));
        Assert.Empty(engine.Observe(46, [Detection()]));
        var resumed = Assert.Single(engine.Observe(47, [Detection()]));
        Assert.Equal("CRITICAL", resumed.Severity);
        Assert.Equal(critical.Episode, resumed.Episode);
    }

    [Fact(DisplayName = "RISK-UT-015-01 | ChangedTrack_StartsItsOwnWarning_WhileOriginalTrackKeepsCritical")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "RISK-UT-015-01")]
    public void ChangedTrack_StartsItsOwnWarning_WhileOriginalTrackKeepsCritical()
    {
        var engine = new RiskDecisionEngine(new());
        for (var t = 0; t <= 5; t++)
            engine.Observe(t, [Detection(track: "original")]);
        engine.Observe(6, [Detection(track: "new")]);
        engine.Observe(7, [Detection(track: "new")]);
        var decisions = engine.Observe(8, [Detection(track: "new"), Detection(track: "original")]);
        var warning = Assert.Single(decisions, decision => decision.TrackId == "new");
        Assert.Equal("WARNING", warning.Severity);
        var original = Assert.Single(decisions, decision => decision.TrackId == "original");
        Assert.Equal("CRITICAL", original.Severity);
        Assert.NotEqual(warning.Episode, original.Episode);
    }

    [Fact(DisplayName = "RISK-UT-016-01 | MissingTracking_DoesNotCountAsNormal_OrSatisfyCriticalHold")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "RISK-UT-016-01")]
    public void MissingTracking_DoesNotCountAsNormal_OrSatisfyCriticalHold()
    {
        var engine = new RiskDecisionEngine(new());
        for (var t = 0; t <= 2; t++)
            engine.Observe(t, [Detection()]);
        Assert.Empty(engine.Observe(3, []));
        Assert.Empty(engine.Observe(20, [Detection()]));
        Assert.Empty(engine.Observe(21, [Detection()]));
        Assert.Equal("WARNING", Assert.Single(engine.Observe(22, [Detection()])).Severity);
        Assert.Equal("CRITICAL", Assert.Single(engine.Observe(25, [Detection()])).Severity);
    }

    [Fact(DisplayName = "RISK-UT-017-01 | RecoveryRequiresSustainedEvidence_ThenNewEpisodeAndCooldown")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "RISK-UT-017-01")]
    public void RecoveryRequiresSustainedEvidence_ThenNewEpisodeAndCooldown()
    {
        var engine = new RiskDecisionEngine(new() { CooldownSeconds = 3 });
        RiskDecision? original = null;
        for (var t = 0; t <= 5; t++)
            original = engine.Observe(t, [Detection()]).SingleOrDefault() ?? original;
        for (var t = 6; t < 15; t++)
            Assert.Equal("CRITICAL", Assert.Single(engine.Observe(t, [Detection("normal")])).Severity);
        Assert.Empty(engine.Observe(15, [Detection("normal")]));
        Assert.Empty(engine.Observe(16, [Detection()]));
        Assert.Empty(engine.Observe(17, [Detection()]));
        var next = Assert.Single(engine.Observe(18, [Detection()]));
        Assert.Equal("WARNING", next.Severity);
        Assert.NotEqual(original!.Episode, next.Episode);
    }

    [Fact(DisplayName = "RISK-UT-018-01 | TracksAndVideoTimestamps_AreIndependentOfCpuTime")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "RISK-UT-018-01")]
    public void TracksAndVideoTimestamps_AreIndependentOfCpuTime()
    {
        var engine = new RiskDecisionEngine(new());
        for (var t = 0; t <= 5; t++)
        {
            var result = engine.Observe(t, [Detection(track: "risk"), Detection("normal", track: "safe")]);
            Assert.DoesNotContain(result, x => x.TrackId == "safe");
            if (t == 5)
                Assert.Equal("CRITICAL", Assert.Single(result).Severity);
        }

        Assert.Empty(engine.Observe(5, [Detection()])); // Different track, one observation.
        Assert.Empty(engine.Observe(4, [Detection(track: "risk")])); // Out-of-order frame ignored.
    }
}
