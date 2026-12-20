using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using SmartPool.Application.Common.Models;
using SmartPool.Application.Interfaces.Repositories;
using SmartPool.Application.Interfaces.Services;

namespace SmartPool.Application.Features.ManageStaffs.LeaveRequests;

public sealed record SubmitStaffLeaveRequestCommand : IRequest<StaffLeaveRequestResponse>
{
    public string Scope { get; init; } = string.Empty;
    public Guid? EmployeeShiftId { get; init; }
    public DateOnly? Date { get; init; }
    public string Reason { get; init; } = string.Empty;
    [BindNever] public Guid EmployeeId { get; set; }
}

public sealed record ListMyStaffLeaveRequestsQuery(int PageIndex = 1, int PageSize = 20)
    : IRequest<PagedResponse<StaffLeaveRequestResponse>>
{
    [BindNever] public Guid EmployeeId { get; set; }
}

public sealed record ListStaffLeaveRequestsQuery(
    string? Status = null, DateOnly? Date = null, DateOnly? FromDate = null,
    DateOnly? ToDate = null, Guid? EmployeeId = null, int PageIndex = 1, int PageSize = 20)
    : IRequest<PagedResponse<StaffLeaveRequestResponse>>;

public sealed record DecideStaffLeaveRequestCommand(Guid Id, string Decision)
    : IRequest<StaffLeaveRequestResponse>
{
    [BindNever] public Guid ActorId { get; set; }
}

public sealed record StaffLeaveShiftView(Guid EmployeeShiftId, string? ShiftName, TimeOnly? StartTime,
    TimeOnly? EndTime, DateOnly? WorkDate);

public sealed record StaffLeaveRequestResponse(
    Guid Id, Guid EmployeeId, string? EmployeeName, string Scope, DateOnly RequestedDate,
    IReadOnlyList<Guid> EmployeeShiftIds, string Reason, string Status, DateTime CreatedAtUtc,
    Guid? DecisionActorId, DateTime? DecisionAtUtc)
{
    public StaffScheduleTaskChanges? TaskChanges { get; init; }
    public IReadOnlyList<StaffLeaveShiftView> Shifts { get; init; } = [];
}

public sealed class SubmitStaffLeaveRequestValidator : AbstractValidator<SubmitStaffLeaveRequestCommand>
{
    public SubmitStaffLeaveRequestValidator()
    {
        RuleFor(item => item.Scope).Must(value => value is "Shift" or "Day")
            .WithMessage("Phạm vi yêu cầu phải là Shift hoặc Day.");
        RuleFor(item => item.EmployeeShiftId).NotEmpty().When(item => item.Scope == "Shift");
        RuleFor(item => item.Date).NotNull().When(item => item.Scope == "Day");
        RuleFor(item => item.EmployeeShiftId).Null().When(item => item.Scope == "Day");
        RuleFor(item => item.Date).Null().When(item => item.Scope == "Shift");
        RuleFor(item => item.Reason).Must(value => !string.IsNullOrWhiteSpace(value))
            .WithMessage("Lý do là bắt buộc.").MaximumLength(2000);
    }
}

public sealed class ListMyStaffLeaveRequestsValidator : AbstractValidator<ListMyStaffLeaveRequestsQuery>
{
    public ListMyStaffLeaveRequestsValidator()
    {
        RuleFor(item => item.PageIndex).InclusiveBetween(1, int.MaxValue / 100);
        RuleFor(item => item.PageSize).InclusiveBetween(1, 100);
    }
}

public sealed class ListStaffLeaveRequestsValidator : AbstractValidator<ListStaffLeaveRequestsQuery>
{
    public ListStaffLeaveRequestsValidator()
    {
        RuleFor(item => item.Status).Must(value => value is null or "Pending" or "Approved" or "Rejected");
        RuleFor(item => item.PageIndex).InclusiveBetween(1, int.MaxValue / 100);
        RuleFor(item => item.PageSize).InclusiveBetween(1, 100);
        RuleFor(item => item.ToDate).GreaterThanOrEqualTo(item => item.FromDate)
            .When(item => item.FromDate.HasValue && item.ToDate.HasValue);
    }
}

public sealed class DecideStaffLeaveRequestValidator : AbstractValidator<DecideStaffLeaveRequestCommand>
{
    public DecideStaffLeaveRequestValidator()
    {
        RuleFor(item => item.Id).NotEmpty();
        RuleFor(item => item.Decision).Must(value => value is "Approve" or "Reject")
            .WithMessage("Quyết định phải là Approve hoặc Reject.");
    }
}

public sealed class SubmitStaffLeaveRequestHandler(IStaffOperations operations)
    : IRequestHandler<SubmitStaffLeaveRequestCommand, StaffLeaveRequestResponse>
{
    public Task<StaffLeaveRequestResponse> Handle(SubmitStaffLeaveRequestCommand request, CancellationToken cancellationToken) =>
        operations.SubmitStaffLeaveRequestAsync(request, cancellationToken);
}

public sealed class ListMyStaffLeaveRequestsHandler(IStaffOperations operations)
    : IRequestHandler<ListMyStaffLeaveRequestsQuery, PagedResponse<StaffLeaveRequestResponse>>
{
    public Task<PagedResponse<StaffLeaveRequestResponse>> Handle(ListMyStaffLeaveRequestsQuery request, CancellationToken cancellationToken) =>
        operations.ListMyStaffLeaveRequestsAsync(request, cancellationToken);
}

public sealed class ListStaffLeaveRequestsHandler(IStaffOperations operations)
    : IRequestHandler<ListStaffLeaveRequestsQuery, PagedResponse<StaffLeaveRequestResponse>>
{
    public Task<PagedResponse<StaffLeaveRequestResponse>> Handle(ListStaffLeaveRequestsQuery request, CancellationToken cancellationToken) =>
        operations.ListStaffLeaveRequestsAsync(request, cancellationToken);
}

public sealed class DecideStaffLeaveRequestHandler(IStaffOperations operations,
    IValidator<DecideStaffLeaveRequestCommand> validator,
    INotificationService? notificationService = null)
    : IRequestHandler<DecideStaffLeaveRequestCommand, StaffLeaveRequestResponse>
{
    public async Task<StaffLeaveRequestResponse> Handle(DecideStaffLeaveRequestCommand request, CancellationToken cancellationToken)
    {
        await validator.ValidateAndThrowAsync(request, cancellationToken);
        var result = await operations.DecideStaffLeaveRequestAsync(request, cancellationToken);
        if (result.Status == "Approved" && result.TaskChanges is not null)
            await StaffScheduleBroadcast.NotifyWaterQualityDutyChangedAsync(notificationService, "LEAVE_APPROVED", cancellationToken);
        return result;
    }
}
