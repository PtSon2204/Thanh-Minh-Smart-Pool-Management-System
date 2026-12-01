using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SmartPool.API.Authorization;
using SmartPool.API.Extensions;
using SmartPool.Application.Features.AccessControlPool.Contracts;
using SmartPool.Application.Features.AccessControlPool.Commands.ConfirmEntry;
using SmartPool.Application.Features.AccessControlPool.Commands.TogglePoolMaintenance;
using SmartPool.Application.Features.AccessControlPool.Commands.UpdatePoolOperationalConfig;
using SmartPool.Application.Features.AccessControlPool.Queries.GetDailyEntrySummary;
using SmartPool.Application.Features.AccessControlPool.Queries.GetEntryHistory;
using SmartPool.Application.Features.AccessControlPool.Queries.GetPoolLiveStatus;
using SmartPool.Application.Features.AccessControlPool.Queries.LookupTicket;
using System.Security.Claims;

namespace SmartPool.API.Controllers
{
    [ApiController]
    [Route("api/pool-access")]
    public sealed class PoolAccessController : ControllerBase
    {
        private readonly ISender _sender;

        public PoolAccessController(ISender sender)
        {
            _sender = sender;
        }

        /// <summary>Tra cứu thông tin và điều kiện vào bể của vé.</summary>
        [HttpPost("lookup")]
        [RequirePermission("ticket_lookup", "read")]
        [ProducesResponseType(typeof(LookupTicketResponse), StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        public async Task<IActionResult> Lookup([FromBody] LookupTicketQuery query, CancellationToken cancellationToken)
        {
            var result = await _sender.Send(query, cancellationToken);
            return ToActionResult(result);
        }

        /// <summary>Xác nhận một lượt vào bể.</summary>
        [HttpPost("entries")]
        [RequirePermission("pool_entry", "create")]
        [ProducesResponseType(typeof(ConfirmEntryResponse), StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        [ProducesResponseType(StatusCodes.Status401Unauthorized)]
        public async Task<IActionResult> Confirm([FromBody] ConfirmEntryCommand command, CancellationToken cancellationToken)
        {
            var operatorId = GetOperatorId();
            if (operatorId is null)
            {
                return Unauthorized();
            }

            command.OperatorId = operatorId.Value;
            var result = await _sender.Send(command, cancellationToken);
            return ToActionResult(result);
        }

        /// <summary>Lấy lịch sử lượt vào bể có phân trang.</summary>
        [HttpGet("entries")]
        [RequirePermission("pool_entry", "read")]
        [ProducesResponseType(typeof(SmartPool.Application.Common.Models.PagedResponse<GetEntryHistoryResponse>), StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        public async Task<IActionResult> GetHistory([FromQuery] GetEntryHistoryQuery query, CancellationToken cancellationToken)
        {
            var result = await _sender.Send(query, cancellationToken);
            return ToActionResult(result);
        }

        /// <summary>Lấy tổng số lượt vào bể đã được chấp nhận trong ngày.</summary>
        [HttpGet("summary")]
        [RequirePermission("pool_entry", "read")]
        [ProducesResponseType(typeof(GetDailyEntrySummaryResponse), StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        public async Task<IActionResult> GetSummary([FromQuery] GetDailyEntrySummaryQuery query, CancellationToken cancellationToken)
        {
            var result = await _sender.Send(query, cancellationToken);
            return ToActionResult(result);
        }

        /// <summary>Lấy số lượng khách hiện tại (số lượt quét vào bể thành công hôm nay).</summary>
        [AllowAnonymous]
        [HttpGet("occupancy")]
        [ProducesResponseType(typeof(GetDailyEntrySummaryResponse), StatusCodes.Status200OK)]
        public async Task<IActionResult> GetOccupancy([FromServices] TimeProvider timeProvider, CancellationToken cancellationToken)
        {
            var today = SmartPool.Application.Common.Time.VietnamTimeBoundary.GetDate(timeProvider);
            var query = new GetDailyEntrySummaryQuery { Date = today };
            var result = await _sender.Send(query, cancellationToken);
            return ToActionResult(result);
        }

        /// <summary>
        /// Lấy toàn bộ thông tin vận hành bể bơi: sức chứa, giờ hoạt động, số vé tại quầy, vé online và số khách đang bơi thời gian thực.
        /// </summary>
        [AllowAnonymous]
        [HttpGet("live-status")]
        public async Task<IActionResult> GetLiveStatus(CancellationToken cancellationToken)
        {
            var result = await _sender.Send(new GetPoolLiveStatusQuery(), cancellationToken);
            return Ok(result);
        }

        /// <summary>
        /// Quản trị viên (Admin) cấu hình lại sức chứa tối đa, ngưỡng cảnh báo, giờ mở/đóng ca sáng và ca chiều.
        /// </summary>
        [HttpPut("operational-config")]
        [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
        public async Task<IActionResult> UpdateOperationalConfig(
            [FromBody] UpdatePoolOperationalConfigCommand command,
            CancellationToken cancellationToken)
        {
            var adminName = User.FindFirstValue(ClaimTypes.Name) ?? "Admin";
            var result = await _sender.Send(command with { AdminName = adminName }, cancellationToken);
            return Ok(result);
        }

        /// <summary>
        /// Quản trị viên (Admin) chủ động xác nhận tạm dừng bể bơi (Maintenance) hoặc mở lại hoạt động (Operating).
        /// </summary>
        [HttpPost("toggle-maintenance")]
        [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
        public async Task<IActionResult> ToggleMaintenance(
            [FromBody] TogglePoolMaintenanceCommand command,
            CancellationToken cancellationToken)
        {
            var adminName = User.FindFirstValue(ClaimTypes.Name) ?? "Admin";
            var result = await _sender.Send(command with { AdminName = adminName }, cancellationToken);
            return Ok(result);
        }

        private Guid? GetOperatorId()
        {
            return User.TryGetUserId(out var operatorId)
                ? operatorId
                : null;
        }

        private ActionResult ToActionResult<T>(PoolAccessValidationResult<T> result)
        {
            return result.IsValid
                ? Ok(result.Value)
                : BadRequest(new ValidationProblemDetails(new Dictionary<string, string[]>(result.Errors!)));
        }
    }
}
