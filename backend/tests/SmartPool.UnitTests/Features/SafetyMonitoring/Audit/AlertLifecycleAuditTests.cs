using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using SmartPool.Application.Features.SafetyMonitoring;
using SmartPool.Application.Interfaces.Services;
using SmartPool.Domain.Entities;

namespace SmartPool.UnitTests.Features.SafetyMonitoring.Audit;

public sealed class AlertLifecycleAuditTests
{
    private readonly Mock<IMonitoringRepository> repository = new(MockBehavior.Strict);
    private readonly Mock<IMonitoringWriteSession> session = new(MockBehavior.Strict);
    private readonly Mock<INotificationService> notifications = new(MockBehavior.Strict);
    private readonly FrozenClock clock = new();
    private Warning? current;
    private readonly List<Warning> added = [];
    private readonly List<Incident> incidents = [];
    private bool committed;
    private readonly List<string> events = [];
    private readonly List<string> prefixes = [];
    private readonly Guid camera = Guid.NewGuid();
    private readonly Guid user = Guid.NewGuid();
    private readonly CancellationTokenSource cancellation = new();
    private SafetyMonitoringService Service => new(repository.Object, notifications.Object, Options.Create(new RiskOptions()), clock,
        NullLogger<SafetyMonitoringService>.Instance);
    private RecordRiskCommand Command(string severity = "WARNING", string? image = "https://example.test/image.jpg") =>
        new(camera, new("track", "episode", severity, .9, 1, [.1, .1, .9, .9]), .9, clock.GetUtcNow().UtcDateTime, image);
    private Warning Existing(string status = "PENDING", string severity = "WARNING", double elapsed = 0) => new() {
        Id = Guid.NewGuid(), CamId = camera, Status = status, SeverityLevel = severity,
        VerifiedAt = clock.GetUtcNow().UtcDateTime.AddSeconds(-elapsed), ImageUrl = "https://example.test/old.jpg", TrackId = "track" };
    private AlertDto Dto() => new(current!.Id, camera, "Camera", "Pool", "track", current.RiskEpisode, current.SeverityLevel,
        current.Status, current.ImageUrl, current.SnapshotStatus, current.IncidentId, current.VerifiedBy, current.VerifiedAt, current.CreatedAt);

    public AlertLifecycleAuditTests()
    {
        session.SetupGet(x => x.Current).Returns(() => current);
        session.Setup(x => x.AddWarning(It.IsAny<Warning>())).Callback<Warning>(w => { added.Add(w); current = w; });
        session.Setup(x => x.AddIncident(It.IsAny<Incident>())).Callback<Incident>(incidents.Add);
        session.Setup(x => x.GetCameraAsync(camera, cancellation.Token)).ReturnsAsync(new Equipment { Id = camera, Name = "Camera", Location = "Pool" });
                repository.Setup(x => x.WithAlertAsync(It.IsAny<Guid>(), It.IsAny<Func<IMonitoringWriteSession, CancellationToken, Task<bool>>>(), cancellation.Token))
            .Returns(async (Guid id, Func<IMonitoringWriteSession, CancellationToken, Task<bool>> apply, CancellationToken ct) => {
                var result = await apply(session.Object, ct); committed = true; return result;
            });
        repository.Setup(x => x.GetAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<bool>(), cancellation.Token)).ReturnsAsync(() => Dto());
        repository.Setup(x => x.FindEpisodeAsync(It.IsAny<string>(), cancellation.Token)).ReturnsAsync(() => current);
        repository.Setup(x => x.WithCameraEpisodeAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Func<IMonitoringWriteSession, CancellationToken, Task<(Guid Id, string? Event)>>>(), cancellation.Token))
            .Returns(async (Guid id, string prefix, Func<IMonitoringWriteSession, CancellationToken, Task<(Guid Id, string? Event)>> apply, CancellationToken ct) => { var result = await apply(session.Object, ct); prefixes.Add(prefix); committed = true; return result; });
        notifications.Setup(x => x.SendToGroupAsync("safety-operators", It.IsAny<string>(), It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .Callback<string, string, object, CancellationToken>((group, name, dto, ct) => { Assert.True(committed); events.Add(name); })
            .Returns(Task.CompletedTask);
    }

    [Fact]
    public async Task RecordRenderedLocalSnapshot_CreatesImageBackedAlertBeforeRemoteUpload()
    {
        var id = Guid.NewGuid();
        var local = LocalSnapshotUrl.For(id, Guid.NewGuid());
        var result = await Service.RecordAsync(Command(image: local) with { AlertId = id }, cancellation.Token);
        Assert.Equal(id, result.Alert.Id);
        Assert.Equal(local, result.Alert.ImageUrl);
        Assert.Single(added);
        Assert.Equal(new[] { "alert_created" }, events);
    }

    [Theory]
    [Trait("Function", "SafetyMonitoringService.RecordAsync")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [InlineData("MSA-AL-UT-002-01", "L01", "PENDING", "WARNING", "WARNING", 0, "ignore")]
    [InlineData("MSA-AL-UT-002-03", "L03", "PENDING", "CRITICAL", "WARNING", 0, "ignore")]
    [InlineData("MSA-AL-UT-002-04", "L04", "PENDING", "CRITICAL", "CRITICAL", 0, "ignore")]
    [InlineData("MSA-AL-UT-002-05", "L05", "CANCELLED", "WARNING", "WARNING", 14.999999, "ignore")]
    [InlineData("MSA-AL-UT-002-09", "L09", "ACKNOWLEDGED", "WARNING", "WARNING", 100, "ignore")]
    [InlineData("MSA-AL-UT-002-11", "L11", "ACKNOWLEDGED", "CRITICAL", "CRITICAL", 100, "ignore")]
    public async Task RecordRisk_ExistingEpisodeNotRearmed_DoesNotWriteOrPublish(string testCaseId, string utcId, string status, string severity, string incoming, double elapsed, string action)
    {
        _ = testCaseId;
        _ = utcId; // Stable case ID appears in the xUnit/TRX display name.
        current = Existing(status, severity, elapsed);
        var old = current;
        var command = Command(incoming);
        var result = await Service.RecordAsync(command, cancellation.Token);
        Assert.Equal(action == "create" ? 1 : 0, added.Count);
        Assert.Equal(action == "ignore" ? 0 : 1, events.Count);
        Assert.Equal(current!.Id, result.Alert.Id);
        if (action == "create")
        {
            Assert.NotEqual(old.Id, current.Id);
            Assert.Equal("PENDING", current.Status);
        }
        else
            Assert.Same(old, current);
        if (action == "escalate")
        {
            Assert.Equal("CRITICAL", current.SeverityLevel);
            Assert.Equal(command.ImageUrl, current.ImageUrl);
        }

        if (action == "ignore")
        {
            Assert.Equal(status, current.Status);
            Assert.Equal(severity, current.SeverityLevel);
        }

        if (action != "ignore")
        {
            Assert.Equal("COMPLETED", current.SnapshotStatus);
            Assert.Equal(clock.GetUtcNow().UtcDateTime, current.UpdatedAt);
        }

        Assert.Empty(incidents);
    }

    [Theory]
    [Trait("Function", "SafetyMonitoringService.RecordAsync")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [InlineData("MSA-AL-UT-002-02", "L02", "PENDING", "WARNING", "CRITICAL", 0, "escalate")]
    public async Task RecordRisk_PendingWarningBecomesCritical_UpdatesSameWarning(string testCaseId, string utcId, string status, string severity, string incoming, double elapsed, string action)
    {
        _ = testCaseId;
        _ = utcId; // Stable case ID appears in the xUnit/TRX display name.
        current = Existing(status, severity, elapsed);
        var old = current;
        var command = Command(incoming);
        var result = await Service.RecordAsync(command, cancellation.Token);
        Assert.Equal(action == "create" ? 1 : 0, added.Count);
        Assert.Equal(action == "ignore" ? 0 : 1, events.Count);
        Assert.Equal(current!.Id, result.Alert.Id);
        if (action == "create")
        {
            Assert.NotEqual(old.Id, current.Id);
            Assert.Equal("PENDING", current.Status);
        }
        else
            Assert.Same(old, current);
        if (action == "escalate")
        {
            Assert.Equal("CRITICAL", current.SeverityLevel);
            Assert.Equal(command.ImageUrl, current.ImageUrl);
        }

        if (action == "ignore")
        {
            Assert.Equal(status, current.Status);
            Assert.Equal(severity, current.SeverityLevel);
        }

        if (action != "ignore")
        {
            Assert.Equal("COMPLETED", current.SnapshotStatus);
            Assert.Equal(clock.GetUtcNow().UtcDateTime, current.UpdatedAt);
        }

        Assert.Empty(incidents);
    }

    [Theory]
    [Trait("Function", "SafetyMonitoringService.RecordAsync")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [InlineData("MSA-AL-UT-002-06", "L06", "CANCELLED", "WARNING", "WARNING", 15, "create")]
    [InlineData("MSA-AL-UT-002-07", "L07", "CANCELLED", "WARNING", "WARNING", 15.000001, "create")]
    [InlineData("MSA-AL-UT-002-08", "L08", "CANCELLED", "WARNING", "CRITICAL", 0, "create")]
    [InlineData("MSA-AL-UT-002-10", "L10", "ACKNOWLEDGED", "WARNING", "CRITICAL", 0, "create")]
    public async Task RecordRisk_ProcessedEpisodeRearmed_CreatesFollowupWarning(string testCaseId, string utcId, string status, string severity, string incoming, double elapsed, string action)
    {
        _ = testCaseId;
        _ = utcId; // Stable case ID appears in the xUnit/TRX display name.
        current = Existing(status, severity, elapsed);
        var old = current;
        var command = Command(incoming);
        var result = await Service.RecordAsync(command, cancellation.Token);
        Assert.Equal(action == "create" ? 1 : 0, added.Count);
        Assert.Equal(action == "ignore" ? 0 : 1, events.Count);
        Assert.Equal(current!.Id, result.Alert.Id);
        if (action == "create")
        {
            Assert.NotEqual(old.Id, current.Id);
            Assert.Equal("PENDING", current.Status);
        }
        else
            Assert.Same(old, current);
        if (action == "escalate")
        {
            Assert.Equal("CRITICAL", current.SeverityLevel);
            Assert.Equal(command.ImageUrl, current.ImageUrl);
        }

        if (action == "ignore")
        {
            Assert.Equal(status, current.Status);
            Assert.Equal(severity, current.SeverityLevel);
        }

        if (action != "ignore")
        {
            Assert.Equal("COMPLETED", current.SnapshotStatus);
            Assert.Equal(clock.GetUtcNow().UtcDateTime, current.UpdatedAt);
        }

        Assert.Empty(incidents);
    }

    [Theory]
    [InlineData("MSA-AL-UT-003-01", "L12", -.1, 0)]
    [InlineData("MSA-AL-UT-003-02", "L13", .5, .5)]
    [InlineData("MSA-AL-UT-003-03", "L14", 1.1, 1)]
    [Trait("Function", "SafetyMonitoringService.RecordAsync")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    public async Task RecordAsync_NewEpisode_PersistsImageAndClampedConfidence(string testCaseId, string utcId, double confidence, double expected)
    {
        _ = testCaseId;
        _ = utcId; // Stable case ID appears in the xUnit/TRX display name.
        var id = Guid.NewGuid();
        var command = Command()with
        {
            Confidence = confidence,
            AlertId = id
        };
        var result = await Service.RecordAsync(command, cancellation.Token);
        var saved = Assert.Single(added);
        Assert.Equal(id, saved.Id);
        Assert.Equal(id, result.Alert.Id);
        Assert.Equal((decimal)expected, saved.Confidence);
        Assert.Equal(command.Decision.Box, saved.Box);
        Assert.Equal(command.ObservedAt, saved.WarningTime);
        Assert.Equal(command.ImageUrl, saved.ImageUrl);
        Assert.NotNull(saved.RiskEpisode);
        Assert.Equal(new[] { "alert_created" }, events);
    }

    [Theory]
    [InlineData("MSA-AL-UT-004-01", "L15", "http://example.test/x")]
    [InlineData("MSA-AL-UT-004-02", "L16", "https://user:pass@example.test/x")]
    [InlineData("MSA-AL-UT-004-03", "L17", "/relative.jpg")]
    [InlineData("MSA-AL-UT-004-04", "L18", "")]
    [InlineData("MSA-AL-UT-004-05", "L19", null)]
    [Trait("Function", "SafetyMonitoringService.RecordAsync")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    public async Task RecordAsync_UntrustedImage_RejectsBeforeRepository(string testCaseId, string utcId, string? image)
    {
        _ = testCaseId;
        _ = utcId; // Stable case ID appears in the xUnit/TRX display name.
        await Assert.ThrowsAsync<ArgumentException>(() => Service.RecordAsync(Command(image: image), cancellation.Token));
        repository.VerifyNoOtherCalls();
        notifications.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("SC-UT-009-01", "L20", "NORMAL")]
    [InlineData("SC-UT-009-02", "L21", "EMERGENCY")]
    [InlineData("SC-UT-009-03", "L22", "warning")]
    [Trait("Function", "SafetyMonitoringService.PrepareSnapshotAsync")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    public async Task PrepareSnapshotAsync_InvalidAiSeverity_RejectsBeforeRead(string testCaseId, string utcId, string severity)
    {
        _ = testCaseId;
        _ = utcId; // Stable case ID appears in the xUnit/TRX display name.
        await Assert.ThrowsAsync<ArgumentException>(() => Service.PrepareSnapshotAsync(Command(severity), cancellation.Token));
        repository.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("SC-UT-010-01", "L23", "none", "WARNING", true)]
    [InlineData("SC-UT-010-02", "L24", "PENDING", "WARNING", false)]
    [InlineData("SC-UT-010-03", "L25", "PENDING", "CRITICAL", true)]
    [Trait("Function", "SafetyMonitoringService.PrepareSnapshotAsync")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    public async Task PrepareSnapshotAsync_CurrentEpisode_ReturnsTargetWithoutMutation(string testCaseId, string utcId, string status, string severity, bool target)
    {
        _ = testCaseId;
        _ = utcId; // Stable case ID appears in the xUnit/TRX display name.
        current = status == "none" ? null : Existing();
        var before = current;
        var result = await Service.PrepareSnapshotAsync(Command(severity), cancellation.Token);
        Assert.Equal(target, result.HasValue);
        Assert.Same(before, current);
        if (before != null && target)
            Assert.Equal(before.Id, result);
        Assert.Empty(added);
        Assert.Empty(events);
        Assert.False(committed);
        repository.Verify(x => x.FindEpisodeAsync(It.IsAny<string>(), cancellation.Token), Times.Once);
        repository.VerifyNoOtherCalls();
    }

    [Theory]
    // Acknowledgement records receipt; only critical/emergency alerts create a
    // pending incident.
    [InlineData("MSA-HI-UT-005-01", "L26", "ACKNOWLEDGED", "WARNING", null)]
    [InlineData("MSA-HI-UT-005-02", "L27", "ACKNOWLEDGED", "CRITICAL", "EMERGENCY")]
    [InlineData("MSA-HI-UT-005-03", "L28", "ACKNOWLEDGED", "EMERGENCY", "EMERGENCY")]
    [InlineData("MSA-HI-UT-005-04", "L29", "CANCELLED", "CRITICAL", null)]
    [Trait("Function", "SafetyMonitoringService.HandleAsync")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-65")]
    [Trait("TestLevel", "Unit")]
    public async Task HandleAsync_PendingAlert_UpdatesAuditAndCreatesOnlyApplicableIncident(string testCaseId, string utcId, string action, string severity, string? incidentSeverity)
    {
        _ = testCaseId;
        _ = utcId; // Stable case ID appears in the xUnit/TRX display name.
        current = Existing(severity: severity);
        var result = await Service.HandleAsync(current.Id, action, user, true, cancellation.Token, severity);
        Assert.Equal(action, result.Status);
        Assert.Equal(user, current.VerifiedBy);
        Assert.Equal(clock.GetUtcNow().UtcDateTime, current.VerifiedAt);
        Assert.Equal(clock.GetUtcNow().UtcDateTime, current.UpdatedAt);
        Assert.Equal(severity, current.SeverityLevel);
        Assert.Equal(severity, result.Severity);
        if (incidentSeverity == null)
        {
            Assert.Empty(incidents);
            Assert.Null(current.IncidentId);
            Assert.Null(result.IncidentId);
            Assert.Equal(new[] { "alert_updated" }, events);
            session.Verify(x => x.GetCameraAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        }
        else
        {
            var incident = Assert.Single(incidents);
            Assert.Equal(incidentSeverity, incident.SeverityLevel);
            Assert.Equal("Pending", incident.Status);
            Assert.Equal(current.Id, incident.WarningId);
            Assert.Equal(current.ImageUrl, incident.ImageIncidents);
            Assert.Equal(camera, incident.CameraId);
            Assert.Equal(user, incident.ReportedBy);
            Assert.Equal(clock.GetUtcNow().UtcDateTime, incident.CreatedAt);
            Assert.Equal(clock.GetUtcNow().UtcDateTime, incident.UpdatedAt);
            Assert.Equal(incident.Id, current.IncidentId);
            Assert.Equal(incident.Id, result.IncidentId);
            Assert.Equal(new[] { "alert_updated", "incident_created" }, events);
        }
    }

    [Theory]
    [InlineData("MSA-AL-UT-005-01", "L30", "ACKNOWLEDGED")]
    [InlineData("MSA-AL-UT-005-02", "L31", "CANCELLED")]
    [Trait("Function", "SafetyMonitoringService.HandleAsync")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-65")]
    [Trait("TestLevel", "Unit")]
    public async Task HandleAsync_AlreadyHandled_RejectsWithoutMutationOrEvent(string testCaseId, string utcId, string status)
    {
        _ = testCaseId;
        _ = utcId; // Stable case ID appears in the xUnit/TRX display name.
        current = Existing(status);
        await Assert.ThrowsAsync<MonitoringConflictException>(() => Service.HandleAsync(current.Id, "ACKNOWLEDGED", user, true, cancellation.Token));
        Assert.Equal(status, current.Status);
        Assert.False(committed);
        Assert.Empty(incidents);
        Assert.Empty(events);
    }

    [Fact(DisplayName = "MSA-AL-UT-006-01 | HandleAsync_AlertMissing_ThrowsKeyNotFoundWithoutEvent")]
    [Trait("Function", "SafetyMonitoringService.HandleAsync")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-65")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "MSA-AL-UT-006-01")]
    public async Task HandleAsync_AlertMissing_ThrowsKeyNotFoundWithoutEvent()
    {
        await Assert.ThrowsAsync<KeyNotFoundException>(() => Service.HandleAsync(Guid.NewGuid(), "CANCELLED", user, true, cancellation.Token));
        Assert.False(committed);
        Assert.Empty(events);
    }

    [Theory]
    [InlineData("MSA-HI-UT-006-01", "WARNING")]
    [InlineData("MSA-HI-UT-006-02", "CRITICAL")]
    [InlineData("MSA-HI-UT-006-03", "EMERGENCY")]
    [Trait("Function", "SafetyMonitoringService.HandleAsync")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-65")]
    [Trait("TestLevel", "Unit")]
    public async Task HandleAsync_ExistingIncident_DoesNotCreateAnother(string testCaseId, string severity)
    {
        _ = testCaseId;
        current = Existing(severity: severity);
        current.IncidentId = Guid.NewGuid();
        var id = current.IncidentId;
        await Service.HandleAsync(current.Id, "ACKNOWLEDGED", user, true, cancellation.Token);
        Assert.Equal(id, current.IncidentId);
        Assert.Empty(incidents);
        Assert.Equal(new[] { "alert_updated" }, events);
    }

    [Fact(DisplayName = "MSA-AL-UT-007-01 | HandleAsync_AcknowledgementWithoutImage_RejectsBeforeMutation")]
    [Trait("Function", "SafetyMonitoringService.HandleAsync")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-65")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "MSA-AL-UT-007-01")]
    public async Task HandleAsync_AcknowledgementWithoutImage_RejectsBeforeMutation()
    {
        current = Existing();
        current.ImageUrl = " ";
        await Assert.ThrowsAsync<MonitoringConflictException>(() => Service.HandleAsync(current.Id, "ACKNOWLEDGED", user, true, cancellation.Token));
        Assert.Equal("PENDING", current.Status);
        Assert.False(committed);
        Assert.Empty(events);
    }

    [Theory]
    [InlineData("MSA-AL-UT-008-01", "L32", "DELETE", null)]
    [InlineData("MSA-AL-UT-008-02", "L33", "acknowledged", null)]
    [InlineData("MSA-AL-UT-008-03", "L34", "CANCELLED", "NORMAL")]
    [Trait("Function", "SafetyMonitoringService.HandleAsync")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-65")]
    [Trait("TestLevel", "Unit")]
    public async Task HandleAsync_InvalidActionOrSeverity_RejectsBeforeRepository(string testCaseId, string utcId, string action, string? severity)
    {
        _ = testCaseId;
        _ = utcId; // Stable case ID appears in the xUnit/TRX display name.
        await Assert.ThrowsAsync<ArgumentException>(() => Service.HandleAsync(Guid.NewGuid(), action, user, true, cancellation.Token, severity));
        repository.VerifyNoOtherCalls();
        notifications.VerifyNoOtherCalls();
    }

    [Fact(DisplayName = "MSA-AL-UT-009-01 | HandleAsync_RepositoryCancelled_PropagatesTokenWithoutPublishing")]
    [Trait("Function", "SafetyMonitoringService.HandleAsync")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-65")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "MSA-AL-UT-009-01")]
    public async Task HandleAsync_RepositoryCancelled_PropagatesTokenWithoutPublishing()
    {
        cancellation.Cancel();
        repository.Setup(x => x.WithAlertAsync(It.IsAny<Guid>(), It.IsAny<Func<IMonitoringWriteSession, CancellationToken, Task<bool>>>(), cancellation.Token)).Returns(Task.FromCanceled<bool>(cancellation.Token));
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Service.HandleAsync(Guid.NewGuid(), "CANCELLED", user, true, cancellation.Token));
        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Empty(events);
    }

    [Fact(DisplayName = "MSA-AL-UT-010-01 | RecordAsync_RepositoryFails_DoesNotReadOrPublish")]
    [Trait("Function", "SafetyMonitoringService.RecordAsync")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "MSA-AL-UT-010-01")]
    public async Task RecordAsync_RepositoryFails_DoesNotReadOrPublish()
    {
        repository.Setup(x => x.WithCameraEpisodeAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Func<IMonitoringWriteSession, CancellationToken, Task<(Guid Id, string? Event)>>>(), cancellation.Token)).ThrowsAsync(new IOException("write failed"));
        await Assert.ThrowsAsync<IOException>(() => Service.RecordAsync(Command(), cancellation.Token));
        repository.Verify(x => x.GetAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Never);
        notifications.VerifyNoOtherCalls();
    }

    [Fact(DisplayName = "MSA-AL-UT-011-01 | RecordAsync_NotificationFails_ReturnsCommittedAlert")]
    [Trait("Function", "SafetyMonitoringService.RecordAsync")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "MSA-AL-UT-011-01")]
    public async Task RecordAsync_NotificationFails_ReturnsCommittedAlert()
    {
        notifications.Setup(x => x.SendToGroupAsync("safety-operators", "alert_created", It.IsAny<object>(), It.IsAny<CancellationToken>())).ThrowsAsync(new IOException("transport failed"));
        var result = await Service.RecordAsync(Command(), cancellation.Token);
        Assert.True(committed);
        Assert.Equal(Assert.Single(added).Id, result.Alert.Id);
        notifications.Verify(x => x.SendToGroupAsync("safety-operators", "alert_created", It.IsAny<object>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("MSA-AL-UT-012-01", "camera")]
    [InlineData("MSA-AL-UT-012-02", "track")]
    [InlineData("MSA-AL-UT-012-03", "episode")]
    [Trait("Function", "SafetyMonitoringService.RecordAsync")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    public async Task RecordAsync_DifferentIdentities_UsesSeparateEpisodePrefixes(string testCaseId, string changed)
    {
        _ = testCaseId;
        var command = Command();
        await Service.RecordAsync(command, cancellation.Token);
        current = null;
        var other = changed switch
        {
            "camera" => command with
            {
                CameraId = Guid.NewGuid()
            },
            "track" => command with
            {
                Decision = command.Decision with
                {
                    TrackId = "other"
                }
            },
            _ => command with
            {
                Decision = command.Decision with
                {
                    Episode = "other"
                }
            }
        };
        await Service.RecordAsync(other, cancellation.Token);
        Assert.Equal(2, prefixes.Distinct().Count());
        Assert.Equal(2, added.Count);
    }

    [Theory]
    [InlineData("SC-UT-011-01", false)]
    [InlineData("SC-UT-011-02", true)]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    public async Task PrepareSnapshotAsync_NewAlert_PreservesReservedIdUnlessAlreadyUsed(string testCaseId, bool reused)
    {
        _ = testCaseId;
        current = reused ? Existing("CANCELLED", elapsed: 15) : null;
        var reserved = current?.Id ?? Guid.NewGuid();
        var target = await Service.PrepareSnapshotAsync(Command()with { AlertId = reserved }, cancellation.Token);
        Assert.NotNull(target);
        Assert.NotEqual(Guid.Empty, target.Value);
        Assert.Equal(!reused, target == reserved);
        Assert.Empty(added);
        Assert.Empty(events);
        Assert.False(committed);
    }

    [Fact(DisplayName = "MSA-HI-UT-007-01 | HandleAsync_UpdatePublicationFails_StillPublishesIncidentAndReturnsCommittedResult")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-65")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "MSA-HI-UT-007-01")]
    public async Task HandleAsync_UpdatePublicationFails_StillPublishesIncidentAndReturnsCommittedResult()
    {
        current = Existing(severity: "CRITICAL");
        notifications.Setup(x => x.SendToGroupAsync("safety-operators", "alert_updated", It.IsAny<object>(), It.IsAny<CancellationToken>())).ThrowsAsync(new IOException("transport failed"));
        var result = await Service.HandleAsync(current.Id, "ACKNOWLEDGED", user, true, cancellation.Token, "CRITICAL");
        Assert.True(committed);
        Assert.Equal("ACKNOWLEDGED", result.Status);
        Assert.Equal(Assert.Single(incidents).Id, result.IncidentId);
        Assert.Equal(new[] { "incident_created" }, events);
    }

    [Theory]
    [InlineData("SC-UT-012-01", "L35", false)]
    [InlineData("SC-UT-012-02", "L36", true)]
    [Trait("Function", "SafetyMonitoringService.CompleteSnapshotAsync")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    public async Task CompleteSnapshotAsync_ExistingAlert_UpdatesPhotoAndLinkedIncident(string testCaseId, string utcId, bool linked)
    {
        _ = testCaseId;
        _ = utcId; // Stable case ID appears in the xUnit/TRX display name.
        current = Existing();
        current.IncidentId = linked ? Guid.NewGuid() : null;
        const string url = "https://example.test/new.jpg";
        if (linked)
            session.Setup(x => x.UpdateIncidentImageAsync(current.IncidentId!.Value, url, cancellation.Token)).Returns(Task.CompletedTask);
        await Service.CompleteSnapshotAsync(current.Id, url, cancellation.Token);
        Assert.Equal(url, current.ImageUrl);
        Assert.Equal("COMPLETED", current.SnapshotStatus);
        Assert.Equal(clock.GetUtcNow().UtcDateTime, current.UpdatedAt);
        Assert.Equal(new[] { "alert_updated" }, events);
        session.Verify(x => x.UpdateIncidentImageAsync(It.IsAny<Guid>(), url, cancellation.Token), linked ? Times.Once : Times.Never);
    }

    [Fact(DisplayName = "MSA-AL-UT-033-01 | CancelExpiredAsync_PendingAlert_CancelsWithoutAttributingUserOrCreatingIncident")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-65")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "MSA-AL-UT-033-01")]
    public async Task CancelExpiredAsync_PendingAlert_CancelsWithoutAttributingUserOrCreatingIncident()
    {
        current = Existing();
        current.VerifiedBy = null;
        await Service.CancelExpiredAsync(current.Id, current.WarningTime, cancellation.Token);
        Assert.Equal("CANCELLED", current.Status);
        Assert.Null(current.VerifiedBy);
        Assert.Equal(clock.GetUtcNow().UtcDateTime, current.VerifiedAt);
        Assert.Equal(clock.GetUtcNow().UtcDateTime, current.UpdatedAt);
        Assert.Empty(incidents);
        Assert.Equal(new[] { "alert_updated" }, events);
    }

    [Theory]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-65")]
    [Trait("TestLevel", "Unit")]
    [InlineData("MSA-AL-UT-034-01", "ACKNOWLEDGED", false)]
    [InlineData("MSA-AL-UT-034-02", "CANCELLED", false)]
    [InlineData("MSA-AL-UT-034-03", "PENDING", true)]
    public async Task CancelExpiredAsync_HandledOrEscalatedSinceSweep_PreservesCurrentDecision(string testCaseId, string status, bool escalated)
    {
        _ = testCaseId;
        current = Existing(status);
        var observed = current.WarningTime;
        if (escalated) current.WarningTime = observed.AddSeconds(1);
        var handledBy = current.VerifiedBy;
        var handledAt = current.VerifiedAt;
        await Service.CancelExpiredAsync(current.Id, observed, cancellation.Token);
        Assert.Equal(status, current.Status);
        Assert.Equal(handledBy, current.VerifiedBy);
        Assert.Equal(handledAt, current.VerifiedAt);
        Assert.Empty(events);
        Assert.Empty(incidents);
    }

    private sealed class FrozenClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);
    }
}
