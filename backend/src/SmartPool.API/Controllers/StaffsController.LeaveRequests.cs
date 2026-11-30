using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SmartPool.API.Authorization;
using SmartPool.API.Extensions;
using SmartPool.Application.Common.Models;
using SmartPool.Application.Features.ManageStaffs.LeaveRequests;
using SmartPool.Domain.Enums;

namespace SmartPool.API.Controllers;

public sealed partial class StaffsController
{
    [HttpPost("leave-requests")]
    [Authorize]
    [ProducesResponseType(typeof(StaffLeaveRequestResponse), StatusCodes.Status201Created)]
    public async Task<IActionResult> SubmitLeaveRequest(
        [FromBody] SubmitStaffLeaveRequestCommand command, CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var employeeId)) return Unauthorized();
        command.EmployeeId = employeeId;
        return await SendAsync(command, cancellationToken, StatusCodes.Status201Created);
    }

    [HttpGet("leave-requests/me")]
    [Authorize]
    [ProducesResponseType(typeof(PagedResponse<StaffLeaveRequestResponse>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMyLeaveRequests(
        [FromQuery] ListMyStaffLeaveRequestsQuery query, CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var employeeId)) return Unauthorized();
        query.EmployeeId = employeeId;
        return await SendAsync(query, cancellationToken);
    }

    [HttpGet("leave-requests")]
    [Authorize(Policy = AuthorizationPolicies.AdminOnly), RequirePermission("staff_schedule", "read")]
    [ProducesResponseType(typeof(PagedResponse<StaffLeaveRequestResponse>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetLeaveRequests(
        [FromQuery] ListStaffLeaveRequestsQuery query, CancellationToken cancellationToken)
    {
        if (!User.HasRole(RoleEnum.ADMIN)) return Forbid();
        return await SendAsync(query, cancellationToken);
    }

    [HttpPost("leave-requests/{id:guid}/decision")]
    [Authorize(Policy = AuthorizationPolicies.AdminOnly), RequirePermission("staff_schedule", "update")]
    [ProducesResponseType(typeof(StaffLeaveRequestResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> DecideLeaveRequest(
        Guid id, [FromBody] DecideStaffLeaveRequestCommand command, CancellationToken cancellationToken)
    {
        if (!User.HasRole(RoleEnum.ADMIN) || !TryGetUserId(out var actorId)) return Forbid();
        command = command with { Id = id, ActorId = actorId };
        return await SendAsync(command, cancellationToken);
    }
}
