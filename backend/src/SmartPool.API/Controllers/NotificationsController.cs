using System.Security.Claims;
using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SmartPool.API.Authorization;
using SmartPool.API.Extensions;
using SmartPool.Application.Features.Notifications;
using SmartPool.Application.Features.Notifications.Commands.CreateNotification;
using SmartPool.Application.Features.Notifications.Commands.MarkNotificationAsRead;
using SmartPool.Application.Features.Notifications.Commands.ReplyCustomerContact;
using SmartPool.Application.Features.Notifications.Commands.SubmitCustomerContact;
using SmartPool.Application.Features.Notifications.Queries.GetCustomerContacts;
using SmartPool.Application.Features.Notifications.Queries.GetNotifications;
using SmartPool.Application.Features.Notifications.Queries.PreviewEmail;

namespace SmartPool.API.Controllers;

[ApiController]
[Route("api/v1/notifications")]
public sealed class NotificationsController : ControllerBase
{
    private readonly ISender _sender;

    public NotificationsController(ISender sender)
    {
        _sender = sender;
    }

    [HttpGet("mine"), Authorize]
    public async Task<IActionResult> GetMine([FromQuery] int page = 1, [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        if (!User.TryGetUserId(out var userId)) return Unauthorized();
        return Ok(await _sender.Send(new GetMyNotificationsQuery(page, pageSize) { UserId = userId }, cancellationToken));
    }

    [HttpPatch("mine/{id:guid}/read"), Authorize]
    public async Task<IActionResult> MarkMineAsRead(Guid id, CancellationToken cancellationToken)
    {
        if (!User.TryGetUserId(out var userId)) return Unauthorized();
        var changed = await _sender.Send(new MarkMyNotificationReadCommand(id) { UserId = userId }, cancellationToken);
        return changed ? Ok(new { success = true }) : NotFound(new { code = "NOTIFICATION_NOT_FOUND" });
    }

    /// <summary>Lấy danh sách thông báo dành cho Admin (có phân trang, lọc theo type, isRead).</summary>
    [HttpGet]
    [RequirePermission("notifications", "read")]
    [ProducesResponseType(typeof(GetNotificationsResult), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetNotifications([FromQuery] GetNotificationsQuery query, CancellationToken cancellationToken)
    {
        var result = await _sender.Send(query, cancellationToken);
        return Ok(result);
    }

    /// <summary>Đánh dấu một thông báo là đã đọc.</summary>
    [HttpPatch("{id:guid}/read")]
    [RequirePermission("notifications", "update")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> MarkAsRead(Guid id, CancellationToken cancellationToken)
    {
        try
        {
            var result = await _sender.Send(new MarkNotificationAsReadCommand(id), cancellationToken);
            return Ok(new { success = result });
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { message = ex.Message });
        }
    }

    /// <summary>Tạo mới một thông báo (dùng nội bộ hoặc test).</summary>
    [HttpPost]
    [RequirePermission("notifications", "create")]
    [ProducesResponseType(typeof(Guid), StatusCodes.Status201Created)]
    public async Task<IActionResult> CreateNotification([FromBody] CreateNotificationCommand command, CancellationToken cancellationToken)
    {
        var id = await _sender.Send(command, cancellationToken);
        return CreatedAtAction(nameof(GetNotifications), new { id }, new { id });
    }

    /// <summary>Gửi email thông báo tự động tới khách hàng.</summary>
    [HttpPost("email/send")]
    [RequirePermission("notifications", "create")]
    [ProducesResponseType(typeof(SmartPool.Application.Features.Notifications.Commands.SendEmailNotification.SendEmailResult), StatusCodes.Status200OK)]
    public async Task<IActionResult> SendEmail([FromBody] SmartPool.Application.Features.Notifications.Commands.SendEmailNotification.SendEmailNotificationCommand command, CancellationToken cancellationToken)
    {
        var result = await _sender.Send(command, cancellationToken);
        return Ok(result);
    }

    /// <summary>Xem trước nội dung HTML của mẫu email.</summary>
    [HttpPost("email/preview")]
    [RequirePermission("notifications", "read")]
    [ProducesResponseType(typeof(string), StatusCodes.Status200OK)]
    public async Task<IActionResult> PreviewEmail([FromBody] SmartPool.Application.Features.Notifications.Queries.PreviewEmail.PreviewEmailQuery query, CancellationToken cancellationToken)
    {
        var html = await _sender.Send(query, cancellationToken);
        return Content(html, "text/html; charset=utf-8");
    }

    /// <summary>Lấy danh sách lịch sử các email đã gửi.</summary>
    [HttpGet("email/history")]
    [RequirePermission("notifications", "read")]
    public async Task<IActionResult> GetEmailHistory([FromQuery] int limit = 50, CancellationToken cancellationToken = default)
    {
        var history = await _sender.Send(new SmartPool.Application.Features.Notifications.Queries.GetEmailHistory.GetEmailHistoryQuery(limit), cancellationToken);
        return Ok(history);
    }

    /// <summary>Khách hàng gửi tin nhắn liên hệ từ trang Liên hệ (lưu qua bảng notifications, không cần bảng mới).</summary>
    [HttpPost("contact")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(SubmitCustomerContactResult), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> SubmitContact([FromBody] SubmitCustomerContactCommand command, CancellationToken cancellationToken)
    {
        try
        {
            var result = await _sender.Send(command, cancellationToken);
            return StatusCode(StatusCodes.Status201Created, result);
        }
        catch (ValidationException ex)
        {
            return BadRequest(new { message = ex.Errors.FirstOrDefault()?.ErrorMessage ?? "Dữ liệu liên hệ không hợp lệ." });
        }
    }

    /// <summary>Lấy danh sách tin nhắn liên hệ của khách hàng cho Ban quản lý.</summary>
    [HttpGet("contacts")]
    [RequirePermission("notifications", "read")]
    [ProducesResponseType(typeof(GetCustomerContactsResult), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetCustomerContacts(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? status = null,
        CancellationToken cancellationToken = default)
    {
        var result = await _sender.Send(new GetCustomerContactsQuery(page, pageSize, status), cancellationToken);
        return Ok(result);
    }

    /// <summary>Admin phản hồi tin nhắn liên hệ của khách hàng qua email thật và cập nhật trạng thái đã phản hồi.</summary>
    [HttpPost("contacts/{id:guid}/reply")]
    [RequirePermission("notifications", "update")]
    [ProducesResponseType(typeof(ReplyCustomerContactResult), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ReplyCustomerContact(
        Guid id,
        [FromBody] ReplyCustomerContactRequest request,
        CancellationToken cancellationToken)
    {
        var actorName = User.FindFirst(ClaimTypes.Name)?.Value
                        ?? User.Identity?.Name
                        ?? "Ban quản lý";
        try
        {
            var result = await _sender.Send(new ReplyCustomerContactCommand
            {
                NotificationId = id,
                Subject = request.Subject,
                ReplyMessage = request.ReplyMessage,
                RepliedByName = actorName
            }, cancellationToken);

            return Ok(result);
        }
        catch (ValidationException ex)
        {
            return BadRequest(new { message = ex.Errors.FirstOrDefault()?.ErrorMessage ?? "Nội dung phản hồi không hợp lệ." });
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { message = ex.Message });
        }
    }

    public sealed record ReplyCustomerContactRequest(string? Subject, string ReplyMessage);
}
