using SmartPool.Application.Features.SafetyMonitoring;

namespace SmartPool.UnitTests.Features.SafetyMonitoring.Audit;

public sealed class RiskBoundaryAuditTests
{
    [Theory]
    [InlineData("CFG-UT-001-01", .499999, true)]
    [InlineData("CFG-UT-001-02", .5, true)]
    [InlineData("CFG-UT-001-03", .500001, false)]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-68")]
    [Trait("TestLevel", "Unit")]
    public void Observe_WarningRatioBoundary_RequiresInclusiveThreshold(string testCaseId, double threshold, bool warning)
    {
        _ = testCaseId;
        var engine = new RiskDecisionEngine(new() { MinObservations = 2, WarningRatio = threshold });
        Assert.Empty(engine.Observe(0, [Detection(label: "normal")]));
        var decisions = engine.Observe(1, [Detection()]);
        Assert.Equal(warning ? 1 : 0, decisions.Count);
        if (warning)
        {
            Assert.Equal("WARNING", decisions[0].Severity);
            Assert.Equal(.5, decisions[0].Ratio);
        }
    }

    [Theory]
    [InlineData("CFG-UT-002-01", .499999, "CRITICAL")]
    [InlineData("CFG-UT-002-02", .5, "CRITICAL")]
    [InlineData("CFG-UT-002-03", .500001, "WARNING")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-68")]
    [Trait("TestLevel", "Unit")]
    public void Observe_CriticalRatioBoundary_RequiresInclusiveThresholdForEntireHold(string testCaseId, double threshold, string severity)
    {
        _ = testCaseId;
        var engine = new RiskDecisionEngine(new() { MinObservations = 2, WindowSeconds = 1, CriticalRatio = threshold, CriticalHoldSeconds = 1 });
        engine.Observe(0, [Detection()]);
        Assert.Equal("WARNING", Assert.Single(engine.Observe(1, [Detection(label: "normal")])).Severity);
        var decision = Assert.Single(engine.Observe(2, [Detection()]));
        Assert.Equal(.5, decision.Ratio);
        Assert.Equal(severity, decision.Severity);
    }

    private static TrackedDetection Detection(double confidence = .9, double[]? box = null, string label = "drowning", string id = "1") =>
        new(id, label, confidence, box ?? [.1, .1, .8, .8]);

    [Theory]
    [InlineData("RISK-UT-001-01", "R01", .599999, false)]
    [InlineData("RISK-UT-001-02", "R02", .6, true)]
    [InlineData("RISK-UT-001-03", "R03", .600001, true)]
    [InlineData("RISK-UT-001-04", "R04", 1, true)]
    [InlineData("RISK-UT-001-05", "R05", 1.000001, false)]
    [InlineData("RISK-UT-001-06", "R06", double.NaN, false)]
    [InlineData("RISK-UT-001-07", "R07", double.PositiveInfinity, false)]
    [InlineData("RISK-UT-001-08", "R08", -.1, false)]
    [Trait("Function", "RiskDecisionEngine.Observe")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    public void Observe_ConfidenceBoundary_CountsOnlyAcceptedEvidence(string testCaseId, string utcId, double confidence, bool accepted)
    {
        _ = testCaseId;
        _ = utcId; // Stable case ID appears in the xUnit/TRX display name.
        var engine = new RiskDecisionEngine(new() { MinObservations = 2 });
        Assert.Empty(engine.Observe(0, [Detection(confidence)]));
        Assert.Equal(accepted ? 1 : 0, engine.Observe(1, [Detection(confidence)]).Count);
    }

    [Theory]
    [InlineData("RISK-UT-002-01", "R09", double.NaN)]
    [InlineData("RISK-UT-002-02", "R10", double.PositiveInfinity)]
    [InlineData("RISK-UT-002-03", "R11", double.NegativeInfinity)]
    [Trait("Function", "RiskDecisionEngine.Observe")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    public void Observe_NonFiniteTimestamp_ThrowsBeforeCreatingTracks(string testCaseId, string utcId, double timestamp)
    {
        _ = testCaseId;
        _ = utcId; // Stable case ID appears in the xUnit/TRX display name.
        var engine = new RiskDecisionEngine(new());
        Assert.Throws<ArgumentOutOfRangeException>(() => engine.Observe(timestamp, [Detection()]));
        Assert.Empty(engine.ActiveTrackIds());
    }

    [Theory]
    [InlineData("RISK-UT-003-01", "R12", "length")]
    [InlineData("RISK-UT-003-02", "R13", "negative")]
    [InlineData("RISK-UT-003-03", "R14", "aboveOne")]
    [InlineData("RISK-UT-003-04", "R15", "zeroWidth")]
    [InlineData("RISK-UT-003-05", "R16", "reversedHeight")]
    [InlineData("RISK-UT-003-06", "R17", "nan")]
    [InlineData("RISK-UT-003-07", "R18", "class")]
    [InlineData("RISK-UT-003-08", "R19", "track")]
    [Trait("Function", "RiskDecisionEngine.Observe")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    public void Observe_InvalidDetection_DoesNotAccumulateEvidence(string testCaseId, string utcId, string invalid)
    {
        _ = testCaseId;
        _ = utcId; // Stable case ID appears in the xUnit/TRX display name.
        var box = invalid switch
        {
            "length" => new double[]
            {
                0,
                0,
                1
            },
            "negative" => [-.1, 0, 1, 1],
            "aboveOne" => [0, 0, 1.1, 1],
            "zeroWidth" => [.1, 0, .1, 1],
            "reversedHeight" => [0, .8, 1, .2],
            "nan" => [0, 0, double.NaN, 1],
            _ => [0, 0, 1, 1]
        };
        var detection = Detection(box: box, label: invalid == "class" ? "person" : "drowning", id: invalid == "track" ? " " : "1");
        var engine = new RiskDecisionEngine(new() { MinObservations = 2 });
        Assert.Empty(engine.Observe(0, [detection]));
        Assert.Empty(engine.Observe(1, [detection]));
        Assert.Empty(engine.ActiveTrackIds());
    }

    [Theory]
    [InlineData("RISK-UT-004-01", "R20", 2.999999, "WARNING")]
    [InlineData("RISK-UT-004-02", "R21", 3, "CRITICAL")]
    [InlineData("RISK-UT-004-03", "R22", 3.000001, "CRITICAL")]
    [Trait("Function", "RiskDecisionEngine.Observe")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    public void Observe_CriticalHoldBoundary_EscalatesAtInclusiveLimit(string testCaseId, string utcId, double elapsed, string severity)
    {
        _ = testCaseId;
        _ = utcId; // Stable case ID appears in the xUnit/TRX display name.
        var engine = new RiskDecisionEngine(new() { MinObservations = 2, MaxObservationGapSeconds = 10 });
        engine.Observe(0, [Detection()]);
        var warning = Assert.Single(engine.Observe(1, [Detection()]));
        var actual = Assert.Single(engine.Observe(1 + elapsed, [Detection()]));
        Assert.Equal(severity, actual.Severity);
        Assert.Equal(warning.Episode, actual.Episode);
    }

    [Theory]
    [InlineData("RISK-UT-005-01", "R23", 120, true)]
    [InlineData("RISK-UT-005-02", "R24", 120.000001, false)]
    [Trait("Function", "RiskDecisionEngine.Observe")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    public void Observe_TrackRetentionBoundary_RemovesOnlyAfterLimit(string testCaseId, string utcId, double age, bool retained)
    {
        _ = testCaseId;
        _ = utcId; // Stable case ID appears in the xUnit/TRX display name.
        var engine = new RiskDecisionEngine(new() { MinObservations = 2 });
        engine.Observe(0, [Detection()]);
        engine.Observe(1, [Detection()]);
        Assert.Empty(engine.Observe(1 + age, []));
        Assert.Equal(retained, engine.ActiveTrackIds().Contains("1"));
    }

    [Fact(DisplayName = "RISK-UT-006-01 | Observe_DuplicateTrack_UsesHighestConfidenceOncePerTimestamp")]
    [Trait("Function", "RiskDecisionEngine.Observe")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "RISK-UT-006-01")]
    public void Observe_DuplicateTrack_UsesHighestConfidenceOncePerTimestamp()
    {
        var engine = new RiskDecisionEngine(new() { MinObservations = 2 });
        Assert.Empty(engine.Observe(0, [Detection(.7, label: "normal"), Detection(.9)]));
        Assert.Empty(engine.Observe(0, [Detection()]));
        Assert.Equal(1, Assert.Single(engine.Observe(1, [Detection()])).Ratio);
    }

    [Theory]
    [InlineData("RISK-UT-007-01", "R25", .999999, true)]
    [InlineData("RISK-UT-007-02", "R26", 1, true)]
    [InlineData("RISK-UT-007-03", "R27", 1.000001, false)]
    [Trait("Function", "RiskDecisionEngine.Observe")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    public void Observe_WindowBoundary_RetainsEvidenceAtInclusiveLimit(string testCaseId, string utcId, double timestamp, bool emitted)
    {
        _ = testCaseId;
        _ = utcId;
        var engine = new RiskDecisionEngine(new() { WindowSeconds = 1, MinObservations = 2 });
        engine.Observe(0, [Detection()]);
        Assert.Equal(emitted ? 1 : 0, engine.Observe(timestamp, [Detection()]).Count);
    }

    [Theory]
    [InlineData("RISK-UT-008-01", "R28", 2.999999, true)]
    [InlineData("RISK-UT-008-02", "R29", 3, true)]
    [InlineData("RISK-UT-008-03", "R30", 3.000001, false)]
    [Trait("Function", "RiskDecisionEngine.Observe")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    public void Observe_ObservationGapBoundary_ResetsWindowOnlyAfterLimit(string testCaseId, string utcId, double timestamp, bool emitted)
    {
        _ = testCaseId;
        _ = utcId;
        var engine = new RiskDecisionEngine(new() { WindowSeconds = 10, MinObservations = 2 });
        engine.Observe(0, [Detection()]);
        Assert.Equal(emitted ? 1 : 0, engine.Observe(timestamp, [Detection()]).Count);
    }

    [Theory]
    [InlineData("RISK-UT-009-01", "R31", .499999, true)]
    [InlineData("RISK-UT-009-02", "R32", .5, false)]
    [InlineData("RISK-UT-009-03", "R33", .500001, false)]
    [Trait("Function", "RiskDecisionEngine.Observe")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    public void Observe_RecoveryHoldBoundary_RequiresSustainedNormalEvidence(string testCaseId, string utcId, double elapsed, bool active)
    {
        _ = testCaseId;
        _ = utcId;
        var engine = new RiskDecisionEngine(new() { WindowSeconds = 1, MinObservations = 2, RecoveryHoldSeconds = .5 });
        engine.Observe(0, [Detection()]);
        engine.Observe(.1, [Detection()]);
        engine.Observe(1.2, [Detection(label: "normal")]);
        engine.Observe(1.3, [Detection(label: "normal")]);
        Assert.Equal(active ? 1 : 0, engine.Observe(1.3 + elapsed, [Detection(label: "normal")]).Count);
        Assert.Equal(active, engine.ActiveTrackIds().Contains("1"));
    }

    [Theory]
    [InlineData("CFG-UT-003-01", "O01", "confidence", 0, true)]
    [InlineData("CFG-UT-003-02", "O02", "confidence", 1, true)]
    [InlineData("CFG-UT-003-03", "O03", "confidence", -.000001, false)]
    [InlineData("CFG-UT-003-04", "O04", "confidence", 1.000001, false)]
    [InlineData("CFG-UT-003-05", "O05", "confidence", double.NaN, false)]
    [InlineData("CFG-UT-003-06", "O06", "window", 0, false)]
    [InlineData("CFG-UT-003-07", "O07", "window", .000001, true)]
    [InlineData("CFG-UT-003-08", "O08", "hold", 0, false)]
    [InlineData("CFG-UT-003-09", "O09", "recoveryHold", 0, false)]
    [InlineData("CFG-UT-003-10", "O10", "gap", 0, false)]
    [InlineData("CFG-UT-003-11", "O11", "cooldown", 0, true)]
    [InlineData("CFG-UT-003-12", "O12", "cooldown", -.000001, false)]
    [InlineData("CFG-UT-003-13", "O13", "observations", 1, false)]
    [InlineData("CFG-UT-003-14", "O14", "observations", 2, true)]
    [InlineData("CFG-UT-003-15", "O15", "warning", .7, false)]
    [InlineData("CFG-UT-003-16", "O16", "recovery", .4, false)]
    [InlineData("CFG-UT-003-17", "O17", "critical", 1, true)]
    [InlineData("CFG-UT-003-18", "O18", "critical", 1.000001, false)]
    [Trait("Function", "RiskOptions.IsValid")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-68")]
    [Trait("TestLevel", "Unit")]
    public void IsValid_ThresholdLimits_ReturnsSourceDefinedValidity(string testCaseId, string utcId, string field, double value, bool expected)
    {
        _ = testCaseId;
        _ = utcId; // Stable case ID appears in the xUnit/TRX display name.
        var options = new RiskOptions();
        switch (field)
        {
            case "confidence":
                options.ConfidenceThreshold = value;
                break;
            case "window":
                options.WindowSeconds = value;
                break;
            case "hold":
                options.CriticalHoldSeconds = value;
                break;
            case "recoveryHold":
                options.RecoveryHoldSeconds = value;
                break;
            case "gap":
                options.MaxObservationGapSeconds = value;
                break;
            case "cooldown":
                options.CooldownSeconds = value;
                break;
            case "observations":
                options.MinObservations = (int)value;
                break;
            case "warning":
                options.WarningRatio = value;
                break;
            case "recovery":
                options.RecoveryRatio = value;
                break;
            case "critical":
                options.CriticalRatio = value;
                break;
        }

        Assert.Equal(expected, options.IsValid());
    }
}
