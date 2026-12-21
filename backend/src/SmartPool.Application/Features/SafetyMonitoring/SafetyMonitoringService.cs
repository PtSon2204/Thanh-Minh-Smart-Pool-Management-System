using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SmartPool.Application.Interfaces.Services;
using SmartPool.Domain.Entities;

namespace SmartPool.Application.Features.SafetyMonitoring;

public sealed class SafetyMonitoringService(IMonitoringRepository repository, INotificationService notifications,
    IOptions<RiskOptions> options, TimeProvider clock, ILogger<SafetyMonitoringService> logger) : ISafetyMonitoringService
{
    private enum WriteAction { Ignore, Create, Escalate }

    private const string ActionAcknowledged = "ACKNOWLEDGED";
    private const string ActionCancelled = "CANCELLED";
    private const string StatusPending = "PENDING";
    private const string StatusCancelled = "CANCELLED";
    private const string SeverityWarning = "WARNING";
    private const string SeverityCritical = "CRITICAL";
    private const string SeverityEmergency = "EMERGENCY";
    private const string AlertCreatedEvent = "alert_created";
    private const string AlertEscalatedEvent = "alert_escalated";
    private const string AlertUpdatedEvent = "alert_updated";
    private const string IncidentCreatedEvent = "incident_created";
    private const string SafetyOperatorGroup = "safety-operators";
    private const string SnapshotCompleted = "COMPLETED";
    private const string IncidentStatusPending = "Pending";

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public Task<AlertDto> GetAsync(Guid id, Guid userId, bool admin, CancellationToken ct) => repository.GetAsync(id, userId, admin, ct);

    public Task<SmartPool.Application.Common.Models.PagedResponse<AlertDto>> ListAsync(GetAlertsQuery query, Guid userId, bool admin, CancellationToken ct)
        => repository.ListAsync(query, userId, admin, ct);

    public async Task<AlertDto> HandleAsync(Guid id, string action, Guid userId, bool admin, CancellationToken ct, string? expectedSeverity = null)
    {
        ValidateAction(action);
        ValidateSeverity(expectedSeverity);
        var createdIncident = await repository.WithAlertAsync(id, async (session, token) =>
        {
            var warning = session.Current ?? throw new KeyNotFoundException();
            if (!string.Equals(warning.Status, StatusPending, StringComparison.OrdinalIgnoreCase))
                throw new MonitoringConflictException("Cảnh báo đã được xử lý. Vui lòng tải lại.");
            if (expectedSeverity is not null
                && !string.Equals(warning.SeverityLevel, expectedSeverity, StringComparison.OrdinalIgnoreCase))
                throw new MonitoringConflictException(
                    "Mức cảnh báo đã thay đổi. Vui lòng kiểm tra mức mới rồi xác nhận lại.",
                    await repository.GetAsync(id, userId, admin, token));
            if (action == ActionAcknowledged && string.IsNullOrWhiteSpace(warning.ImageUrl))
                throw new MonitoringConflictException("Cảnh báo cũ chưa có ảnh chụp. Vui lòng chờ ảnh được xử lý trước khi xác nhận.");

            ApplyManualDecision(warning, action, userId);

            // Chỉ tạo incident cho cảnh cứu hộ (CRITICAL/EMERGENCY) đã xác nhận,
            // camera hợp lệ và chưa có incident; mỗi alert một incident duy nhất.
            if (action == ActionAcknowledged
                && warning.IncidentId is null
                && warning.SeverityLevel.ToUpperInvariant() is SeverityCritical or SeverityEmergency
                && warning.CamId is Guid cameraId)
            {
                var camera = await session.GetCameraAsync(cameraId, token);
                var incident = CreateIncident(warning, camera, userId, Now);
                session.AddIncident(incident);
                warning.IncidentId = incident.Id;//tạo liên kết giữa cảnh báo và incident để tránh tạo incident trùng lặp cho cùng một cảnh báo.
                return true;
            }

            return false;
        }, ct);

        var dto = await repository.GetAsync(id, userId, admin, ct);
        await PublishAsync(AlertUpdatedEvent, dto);
        if (createdIncident) await PublishAsync(IncidentCreatedEvent, dto);
        return dto;
    }

    public async Task<RiskWriteResult> RecordAsync(RecordRiskCommand command, CancellationToken ct)
    {
        Validate(command);
        RequireImage(command.ImageUrl);
        var prefix = EpisodePrefix(command);
        var result = await repository.WithCameraEpisodeAsync(command.CameraId, prefix,
            (session, _) =>
            {
                var current = session.Current;
                var action = Decide(current, command, Now);
                if (action == WriteAction.Ignore)
                    return Task.FromResult((Id: current!.Id, Event: (string?)null));

                Warning warning;
                if (action == WriteAction.Create)
                {
                    warning = CreateWarning(command, current, prefix, Now);
                    session.AddWarning(warning);
                }
                else
                {
                    warning = current!;
                    EscalateWarning(warning, command, Now);
                }

                var eventName = action == WriteAction.Create ? AlertCreatedEvent : AlertEscalatedEvent;
                return Task.FromResult((Id: warning.Id, Event: (string?)eventName));
            }, ct);
        var dto = await repository.GetAsync(result.Id, Guid.Empty, true, ct);
        if (result.Event is not null) await PublishAsync(result.Event, dto);
        return new(dto);
    }

    public async Task<Guid?> PrepareSnapshotAsync(RecordRiskCommand command, CancellationToken ct)
    {
        Validate(command);
        var current = await repository.FindEpisodeAsync(EpisodePrefix(command), ct);
        var decision = Decide(current, command, Now);
        return decision switch
        {
            WriteAction.Ignore => null,
            WriteAction.Escalate => current!.Id,
            _ => command.AlertId.HasValue && command.AlertId != current?.Id ? command.AlertId.Value : Guid.NewGuid(),
        };
    }

    public Task CompleteSnapshotAsync(Guid id, string url, CancellationToken ct)
        => CompleteSnapshotCoreAsync(id, null, url, ct);

    public Task ReplaceLocalSnapshotAsync(Guid id, string expectedUrl, string url, CancellationToken ct)
        => CompleteSnapshotCoreAsync(id, expectedUrl, url, ct);

    private async Task CompleteSnapshotCoreAsync(Guid id, string? expectedUrl, string url, CancellationToken ct)
    {
        RequireImage(url);
        var changed = await repository.WithAlertAsync(id, async (session, token) =>
        {
            var warning = session.Current ?? throw new KeyNotFoundException();
            if (expectedUrl != null)
                await session.ReplaceIncidentSnapshotReferencesAsync(expectedUrl, url, token);
            // An older WARNING upload must never replace the newer CRITICAL image.
            if (expectedUrl != null && warning.ImageUrl != expectedUrl) return false;
            MarkSnapshotCompleted(warning, url);
            if (warning.IncidentId is Guid incidentId)
                await session.UpdateIncidentImageAsync(incidentId, url, token);
            return true;
        }, ct);
        if (changed) await PublishAsync(AlertUpdatedEvent, await repository.GetAsync(id, Guid.Empty, true, ct));
    }

    public async Task CancelExpiredAsync(Guid id, DateTime expectedObservedAt, CancellationToken ct)
    {
        var changed = await repository.WithAlertAsync(id, (session, _) =>
        {
            var warning = session.Current;
            // The same lock as manual decisions/escalations protects a newer
            // alert version or a user's decision from a delayed expiry sweep.
            if (warning is null || !string.Equals(warning.Status, StatusPending, StringComparison.OrdinalIgnoreCase)
                || warning.WarningTime != expectedObservedAt)
                return Task.FromResult(false);

            warning.Status = StatusCancelled;
            warning.VerifiedBy = null;
            warning.VerifiedAt = Now;
            warning.UpdatedAt = Now;
            return Task.FromResult(true);
        }, ct);
        if (changed) await PublishAsync(AlertUpdatedEvent, await repository.GetAsync(id, Guid.Empty, true, ct));
    }

    private void ApplyManualDecision(Warning warning, string action, Guid userId)
    {
        var now = Now;
        warning.Status = action;
        warning.VerifiedBy = userId;
        warning.VerifiedAt = now;
        warning.UpdatedAt = now;
    }

    private void MarkSnapshotCompleted(Warning warning, string imageUrl)
    {
        var now = Now;
        warning.ImageUrl = imageUrl;
        warning.SnapshotStatus = SnapshotCompleted;
        warning.UpdatedAt = now;
    }

    private static Incident CreateIncident(Warning warning, Equipment camera, Guid userId, DateTime now) => new()
    {
        Id = Guid.NewGuid(),
        WarningId = warning.Id,
        CameraId = camera.Id,
        Location = camera.Location,
        Title = $"Cảnh báo cứu hộ: {camera.Name}",
        Description = $"AI phát hiện nguy cơ tại {camera.Location}. Track {warning.TrackId}.",
        SeverityLevel = SeverityEmergency,
        ReportedBy = userId,
        IncidentTime = warning.WarningTime,
        Status = IncidentStatusPending,
        ImageIncidents = warning.ImageUrl,
        CreatedAt = now,
        UpdatedAt = now,
    };

    private static Warning CreateWarning(RecordRiskCommand command, Warning? current, string prefix, DateTime now) => new()
    {
        Id = command.AlertId.HasValue && command.AlertId != current?.Id ? command.AlertId.Value : Guid.NewGuid(),
        CamId = command.CameraId,
        TrackId = command.Decision.TrackId,
        RiskEpisode = prefix + Guid.NewGuid().ToString("N"),
        WarningTime = command.ObservedAt,
        SeverityLevel = command.Decision.Severity,
        Status = StatusPending,
        Confidence = (decimal)Math.Clamp(command.Confidence, 0, 1),
        Box = command.Decision.Box,
        ImageUrl = command.ImageUrl!,
        SnapshotStatus = SnapshotCompleted,
        CreatedAt = now,
        UpdatedAt = now,
    };

    private static void EscalateWarning(Warning warning, RecordRiskCommand command, DateTime now)
    {
        warning.SeverityLevel = SeverityCritical;
        warning.UpdatedAt = now;
        warning.WarningTime = command.ObservedAt;
        warning.Confidence = (decimal)Math.Clamp(command.Confidence, 0, 1);
        warning.Box = command.Decision.Box;
        warning.ImageUrl = command.ImageUrl!;
        warning.SnapshotStatus = SnapshotCompleted;
    }

    // Quyết định ghi cảnh báo mới khi nhận một risk event:
    // - Chưa có cảnh báo (current == null) => tạo mới.
    // - Đang PENDING: chỉ nâng cấp WARNING -> CRITICAL, còn lại bỏ qua (chống trùng).
    // - Đã CANCELLED/handle: tạo mới nếu có thể (critical hoặc hết cooldown).
    private WriteAction Decide(Warning? current, RecordRiskCommand command, DateTime now)
    {
        if (current is null) return WriteAction.Create;

        var isCriticalEscalation = current.SeverityLevel == SeverityWarning && command.Decision.Severity == SeverityCritical;
        if (current.Status == StatusPending)
            return isCriticalEscalation ? WriteAction.Escalate : WriteAction.Ignore;

        var cooldownElapsed = now - current.VerifiedAt >= TimeSpan.FromSeconds(options.Value.Clone().CooldownSeconds);
        var canCreate = isCriticalEscalation || (current.Status == StatusCancelled && cooldownElapsed);
        return canCreate ? WriteAction.Create : WriteAction.Ignore;
    }

    private static void Validate(RecordRiskCommand command)
    {
        if (command.Decision.Severity is not (SeverityWarning or SeverityCritical))
            throw new ArgumentException("Invalid risk event.");
    }

    private static void RequireImage(string? url)
    {
        var hasValidImage = Uri.TryCreate(url, UriKind.Absolute, out var image)
            && image.Scheme == "https"
            && string.IsNullOrEmpty(image.UserInfo);
        if (!hasValidImage && !LocalSnapshotUrl.IsValid(url))
            throw new ArgumentException("Cảnh báo phải có ảnh hợp lệ trước khi lưu.");
    }

    private static string EpisodePrefix(RecordRiskCommand command) =>
        RiskEpisodeIdentity.Prefix(command.CameraId, command.Decision.TrackId, command.Decision.Episode);

    private static void ValidateAction(string action)
    {
        if (action is not (ActionAcknowledged or ActionCancelled))
            throw new ArgumentException("Thao tác không hợp lệ.");
    }

    private static void ValidateSeverity(string? severity)
    {
        if (severity is not (null or SeverityWarning or SeverityCritical or SeverityEmergency))
            throw new ArgumentException("Mức cảnh báo không hợp lệ.");
    }

    private async Task PublishAsync(string name, AlertDto dto)
    {
        try
        {
            await notifications.SendToGroupAsync(SafetyOperatorGroup, name, dto);
        }
        catch (Exception)
        {
            // Sự kiện realtime thất bại không làm mất cảnh báo: client tự khắc phục bằng polling.
            logger.LogWarning("Monitoring event delivery failed: {Event} {AlertId}. Clients recover through polling.", name, dto.Id);
        }
    }
}
