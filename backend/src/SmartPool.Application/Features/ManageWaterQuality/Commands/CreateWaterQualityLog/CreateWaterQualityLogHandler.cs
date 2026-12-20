using System.Net;
using System.Text;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using SmartPool.Application.Features.ManageWaterQuality.Dtos;
using SmartPool.Application.Features.ManageWaterQuality.OperationalTasks;
using SmartPool.Application.Features.ManageWaterQuality.Services;
using SmartPool.Application.Interfaces.Repositories;
using SmartPool.Application.Interfaces.Services;
using SmartPool.Domain.Entities;

namespace SmartPool.Application.Features.ManageWaterQuality.Commands.CreateWaterQualityLog;

public sealed class CreateWaterQualityLogHandler : IRequestHandler<CreateWaterQualityLogCommand, WaterQualityLogDto>
{
    private readonly IWaterQualityOperations _operations;
    private readonly IWaterQualityEvaluator _evaluator;
    private readonly IValidator<CreateWaterQualityLogCommand> _validator;
    private readonly ICurrentUser _currentUser;
    private readonly INotificationService _notificationService;
    private readonly INotificationOperations _notificationOperations;
    private readonly IUserOperations _userOperations;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<CreateWaterQualityLogHandler> _logger;
    private readonly IEmailService? _emailService;

    public CreateWaterQualityLogHandler(
        IWaterQualityOperations operations,
        IWaterQualityEvaluator evaluator,
        IValidator<CreateWaterQualityLogCommand> validator,
        ICurrentUser currentUser,
        INotificationService notificationService,
        INotificationOperations notificationOperations,
        IUserOperations userOperations,
        TimeProvider timeProvider,
        ILogger<CreateWaterQualityLogHandler> logger,
        IEmailService? emailService = null)
    {
        _operations = operations;
        _evaluator = evaluator;
        _validator = validator;
        _currentUser = currentUser;
        _notificationService = notificationService;
        _notificationOperations = notificationOperations;
        _userOperations = userOperations;
        _timeProvider = timeProvider;
        _logger = logger;
        _emailService = emailService;
    }

    public async Task<WaterQualityLogDto> Handle(CreateWaterQualityLogCommand request, CancellationToken cancellationToken)
    {
        await _validator.ValidateAndThrowAsync(request, cancellationToken);

        var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;
        var inspectorId = _currentUser.UserId;
        if (!inspectorId.HasValue || inspectorId == Guid.Empty)
        {
            throw new UnauthorizedAccessException("Người đo không hợp lệ hoặc phiên đăng nhập đã hết hạn.");
        }
        var isLifeguard = _currentUser.IsInRole("LIFEGUARD");
        if (!isLifeguard)
        {
            throw new UnauthorizedAccessException("Chỉ nhân viên cứu hộ mới có quyền thực hiện đo chất lượng nước.");
        }

        var evaluation = _evaluator.Evaluate(request.PhValue, request.FreeChlorineMgL, request.IsWaterClear);

        var log = new WaterQualityLog
        {
            Id = Guid.NewGuid(),
            InspectionTime = nowUtc, // Luôn ghi nhận thời gian thực tế đo (real-time UTC)
            PhValue = request.PhValue,
            FreeChlorineMgL = request.FreeChlorineMgL,
            IsWaterClear = request.IsWaterClear,
            Source = "Manual",
            InspectedBy = inspectorId.Value,
            EquipmentId = request.EquipmentId,
            OperationalTaskId = request.OperationalTaskId,
            SourceEventId = null,
            Status = evaluation.Status,
            Recommendation = evaluation.Recommendation,
            EvaluationVersion = evaluation.EvaluationVersion,
            Notes = request.Notes,
            CreatedAt = nowUtc
        };

        var taskExecution = request.OperationalTaskId.HasValue
            ? new OperationalTaskExecutionAuthorization(false, true, false,
                request.ExpectedTaskRevision, request.ExpectedAssigneeId)
            : null;
        var createdDto = await _operations.CreateWaterQualityLogAsync(log, cancellationToken, taskExecution);

        var normalizedEvidenceUrls = WaterQualityEvidenceCodec.NormalizeUrls(request.EvidenceImageUrls);
        if (normalizedEvidenceUrls.Count > 0)
        {
            var evidenceLogId = createdDto.Id != Guid.Empty ? createdDto.Id : log.Id;
            await _operations.SaveWaterQualityEvidenceAsync(evidenceLogId, inspectorId.Value, normalizedEvidenceUrls, cancellationToken);
            createdDto.EvidenceImageUrls = normalizedEvidenceUrls;
        }

        await BroadcastWaterQualityUpdatedAsync(createdDto, cancellationToken);

        // Mọi chỉ số ngoài khoảng an toàn đều gửi cảnh báo ngay tới Admin
        if (evaluation.Status != WaterQualityConstants.StatusWithinLimits)
        {
            await TriggerDangerAlertAsync(createdDto, cancellationToken);
        }

        // Chỉ gửi thông báo phân công Lịch trực bể ngày mai khi chỉ số hôm nay vẫn an toàn và hệ thống thực sự tạo lịch D+1
        if (createdDto.ThreeDayTrendDetected && createdDto.GeneratedNextDayDutyId.HasValue)
        {
            await TriggerTrendDutyNoticeAsync(createdDto, cancellationToken);
        }

        return createdDto;
    }

    private async Task BroadcastWaterQualityUpdatedAsync(WaterQualityLogDto dto, CancellationToken cancellationToken)
    {
        try
        {
            await _notificationService.SendToAllAsync("WaterQualityUpdated", new
            {
                id = dto.Id,
                status = dto.Status,
                phValue = dto.PhValue,
                freeChlorineMgL = dto.FreeChlorineMgL,
                inspectionTime = dto.InspectionTime,
                operationalTaskId = dto.OperationalTaskId,
                threeDayTrendDetected = dto.ThreeDayTrendDetected,
                generatedNextDayDutyId = dto.GeneratedNextDayDutyId,
                generatedNextDayDutyDate = dto.GeneratedNextDayDutyDate
            }, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[CreateWaterQualityLogHandler] Không thể phát SignalR WaterQualityUpdated cho log {Id}", dto.Id);
        }
    }

    private async Task TriggerTrendDutyNoticeAsync(WaterQualityLogDto dto, CancellationToken cancellationToken)
    {
        try
        {
            var admins = await _userOperations.GetUsersByRoleAsync("ADMIN", cancellationToken);
            if (admins.Count == 0)
            {
                return;
            }

            var dutyDateText = dto.GeneratedNextDayDutyDate.HasValue
                ? dto.GeneratedNextDayDutyDate.Value.ToString("dd/MM/yyyy")
                : "ngày mai";
            var chemicalsText = dto.TrendSuggestedChemicals.Count > 0
                ? $" Hóa chất đề xuất: {string.Join(", ", dto.TrendSuggestedChemicals)}."
                : string.Empty;
            var title = "PHÁT HIỆN NƯỚC ĐI XUỐNG 3 NGÀY — ĐÃ TẠO LỊCH TRỰC BỂ";
            var content = $"{dto.ThreeDayTrendSummary}{chemicalsText} Hệ thống đã tạo lịch trực bể ngày {dutyDateText} ở trạng thái chờ Admin phân công.";

            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var notifs = admins.Select(admin => new Notification
            {
                Id = Guid.NewGuid(),
                UserId = admin.Id,
                Title = title,
                Content = content,
                Type = "WATER_QUALITY_TREND_DUTY",
                IsRead = false,
                CreatedAt = now
            }).ToList();

            await _notificationOperations.AddRangeAsync(notifs, cancellationToken);

            foreach (var notif in notifs)
            {
                await _notificationService.SendToUserAsync(
                    notif.UserId.ToString(),
                    "ReceiveNotification",
                    new
                    {
                        id = notif.Id,
                        title = notif.Title,
                        content = notif.Content,
                        type = notif.Type,
                        isRead = false,
                        createdAt = notif.CreatedAt
                    },
                    cancellationToken);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[CreateWaterQualityLogHandler] Không thể gửi thông báo lịch trực xu hướng 3 ngày cho log {Id}", dto.Id);
        }
    }

    private static readonly TimeZoneInfo VietnamTimeZone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");

    private async Task TriggerDangerAlertAsync(WaterQualityLogDto dto, CancellationToken cancellationToken)
    {
        try
        {
            var vnTime = TimeZoneInfo.ConvertTimeFromUtc(
                DateTime.SpecifyKind(dto.InspectionTime, DateTimeKind.Utc), VietnamTimeZone);
            var title = "CẢNH BÁO NƯỚC VƯỢT NGƯỠNG — CẦN XEM XÉT ĐÓNG CỬA BỂ";
            var content = $"Phiếu đo lúc {vnTime:dd/MM/yyyy HH:mm} ngoài khoảng an toàn (pH: {dto.PhValue:F2}, Clo: {dto.FreeChlorineMgL:F2} mg/L). {dto.Recommendation} Đề xuất Admin kiểm tra ngay và xem xét tạm đóng cửa bể bơi để xử lý.";

            var admins = await _userOperations.GetUsersByRoleAsync("ADMIN", cancellationToken);
            var notifs = admins.Select(admin => new Notification
            {
                Id = Guid.NewGuid(),
                UserId = admin.Id,
                Title = title,
                Content = content,
                Type = "WATER_QUALITY_ALERT",
                IsRead = false,
                CreatedAt = _timeProvider.GetUtcNow().UtcDateTime
            }).ToList();

            if (notifs.Count > 0)
            {
                await _notificationOperations.AddRangeAsync(notifs, cancellationToken);

                foreach (var notif in notifs)
                {
                    await _notificationService.SendToUserAsync(
                        notif.UserId.ToString(),
                        "ReceiveNotification",
                        new
                        {
                            id = notif.Id,
                            title = notif.Title,
                            content = notif.Content,
                            type = notif.Type,
                            isRead = false,
                            createdAt = notif.CreatedAt
                        },
                        cancellationToken);
                }
            }

            await _notificationService.SendToAllAsync("water_quality_danger", new
            {
                dto.Id,
                dto.InspectionTime,
                dto.PhValue,
                dto.FreeChlorineMgL,
                dto.Status,
                dto.Recommendation,
                Title = title,
                Message = content
            }, cancellationToken);

            await SendDangerAlertEmailAsync(dto, vnTime, admins, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[CreateWaterQualityLogHandler] Không thể gửi cảnh báo SignalR/Notification cho Danger log {Id}", dto.Id);
        }
    }

    private async Task SendDangerAlertEmailAsync(
        WaterQualityLogDto dto,
        DateTime vnTime,
        IReadOnlyList<User> admins,
        CancellationToken cancellationToken)
    {
        if (_emailService is null)
        {
            return;
        }

        var adminEmails = admins
            .Select(a => a.Email)
            .Where(e => !string.IsNullOrWhiteSpace(e))
            .Select(e => e!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (adminEmails.Count == 0)
        {
            return;
        }

        try
        {
            var inspectorDisplay = WebUtility.HtmlEncode(dto.InspectorName ?? "Nhân viên cứu hộ");
            var clarityDisplay = dto.IsWaterClear switch
            {
                false => "<span style='color:#dc2626;font-weight:bold;'>Bị đục / Có cặn</span>",
                true => "<span style='color:#16a34a;font-weight:bold;'>Trong vắt</span>",
                _ => "Không quan sát"
            };

            var phColor = dto.PhValue < WaterQualityConstants.IdealPhMin || dto.PhValue > WaterQualityConstants.IdealPhMax
                ? "#dc2626"
                : "#16a34a";
            var clColor = dto.FreeChlorineMgL < WaterQualityConstants.IdealChlorineMin || dto.FreeChlorineMgL > WaterQualityConstants.IdealChlorineMax
                ? "#dc2626"
                : "#16a34a";

            var solutionHtml = BuildDangerSolutionHtml(dto);
            var notesHtml = string.IsNullOrWhiteSpace(dto.Notes)
                ? string.Empty
                : $"<p style='margin:12px 0 0;font-size:13px;color:#4b5563;'><strong>Ghi chú:</strong> {WebUtility.HtmlEncode(dto.Notes)}</p>";

            var subject = $"[Cảnh báo khẩn] Chất lượng nước bể bơi vượt ngưỡng an toàn ({vnTime:dd/MM/yyyy HH:mm})";
            var htmlBody = $@"
                <div style='font-family:Arial,sans-serif;max-width:720px;margin:0 auto;border:1px solid #fecaca;border-radius:8px;overflow:hidden;'>
                    <div style='background:#dc2626;color:#ffffff;padding:16px 20px;text-align:center;'>
                        <h2 style='margin:0;font-size:18px;'>CẢNH BÁO NGUY HIỂM: CHẤT LƯỢNG NƯỚC VƯỢT NGƯỠNG AN TOÀN</h2>
                        <p style='margin:6px 0 0;font-size:13px;opacity:0.95;'>Hệ thống SmartPool Management - Bể bơi Thành Minh</p>
                    </div>
                    <div style='padding:20px;background:#ffffff;color:#1f2937;'>
                        <p style='font-size:14px;line-height:1.6;margin-top:0;'>
                            Kính gửi Ban Quản lý / Quản trị viên,<br/>
                            <strong>{inspectorDisplay}</strong> vừa ghi nhận phiếu đo chất lượng nước ở mức <strong>Danger (Vượt ngưỡng an toàn)</strong> lúc <strong>{vnTime:dd/MM/yyyy HH:mm:ss}</strong>.
                        </p>
                        <table style='width:100%;border-collapse:collapse;margin:14px 0;font-size:13px;'>
                            <tr style='background:#fef2f2;border-bottom:1px solid #fecaca;'>
                                <th style='padding:10px;text-align:left;'>Chỉ số</th>
                                <th style='padding:10px;text-align:left;'>Giá trị đo</th>
                                <th style='padding:10px;text-align:left;'>Ngưỡng chuẩn</th>
                            </tr>
                            <tr style='border-bottom:1px solid #e5e7eb;'>
                                <td style='padding:10px;'>Độ pH</td>
                                <td style='padding:10px;font-weight:bold;color:{phColor};'>{dto.PhValue:F2}</td>
                                <td style='padding:10px;color:#4b5563;'>7.20 – 7.80</td>
                            </tr>
                            <tr style='border-bottom:1px solid #e5e7eb;'>
                                <td style='padding:10px;'>Clo tự do</td>
                                <td style='padding:10px;font-weight:bold;color:{clColor};'>{dto.FreeChlorineMgL:F2} mg/L</td>
                                <td style='padding:10px;color:#4b5563;'>1.00 – 3.00 mg/L</td>
                            </tr>
                            <tr style='border-bottom:1px solid #e5e7eb;'>
                                <td style='padding:10px;'>Độ trong của nước</td>
                                <td style='padding:10px;'>{clarityDisplay}</td>
                                <td style='padding:10px;color:#4b5563;'>Trong vắt</td>
                            </tr>
                        </table>
                        {solutionHtml}
                        {notesHtml}
                        <div style='margin-top:18px;padding:12px 14px;background:#fff7ed;border-left:4px solid #ea580c;border-radius:4px;font-size:13px;color:#9a3412;'>
                            Hệ thống đã tự động giao công việc xử lý nước trong ngày. Đề xuất Admin kiểm tra ngay và cân nhắc chuyển trạng thái bể sang <strong>Maintenance</strong> tại trang Quản lý vận hành bể bơi nếu cần tạm dừng phục vụ.
                        </div>
                    </div>
                </div>";

            await _emailService.SendAsync(adminEmails, subject, htmlBody, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[CreateWaterQualityLogHandler] Không thể gửi email cảnh báo Danger cho log {Id}", dto.Id);
        }
    }

    private static string BuildDangerSolutionHtml(WaterQualityLogDto dto)
    {
        if (dto.ChemicalDosages.Count == 0)
        {
            return $"<div style='background:#fef2f2;border:1px solid #fecaca;border-radius:6px;padding:12px;font-size:13px;color:#991b1b;'><strong>Giải pháp xử lý:</strong> {WebUtility.HtmlEncode(dto.Recommendation ?? string.Empty)}</div>";
        }

        var rows = new StringBuilder();
        foreach (var item in dto.ChemicalDosages)
        {
            var amount = WebUtility.HtmlEncode(WaterQualityEvaluator.FormatQuantity(item.TotalAmount, item.Unit));
            rows.Append($@"
                <tr style='border-bottom:1px solid #e5e7eb;'>
                    <td style='padding:9px;font-weight:bold;color:#1d4ed8;'>{WebUtility.HtmlEncode(item.ChemicalName)}</td>
                    <td style='padding:9px;color:#374151;'>{WebUtility.HtmlEncode(item.Purpose)}</td>
                    <td style='padding:9px;font-weight:bold;color:#dc2626;white-space:nowrap;'>{amount}</td>
                    <td style='padding:9px;color:#4b5563;'>{WebUtility.HtmlEncode(item.ApplicationNote)}</td>
                </tr>");
        }

        return $@"
            <div style='margin-top:14px;'>
                <strong style='font-size:13px;color:#1d4ed8;'>Giải pháp châm hóa chất đề xuất:</strong>
                <table style='width:100%;border-collapse:collapse;margin-top:8px;font-size:12.5px;border:1px solid #e5e7eb;'>
                    <thead>
                        <tr style='background:#f9fafb;border-bottom:2px solid #e5e7eb;text-align:left;'>
                            <th style='padding:8px;'>Hóa chất</th>
                            <th style='padding:8px;'>Mục đích</th>
                            <th style='padding:8px;'>Lượng châm</th>
                            <th style='padding:8px;'>Cách thực hiện</th>
                        </tr>
                    </thead>
                    <tbody>{rows}</tbody>
                </table>
            </div>";
    }
}
