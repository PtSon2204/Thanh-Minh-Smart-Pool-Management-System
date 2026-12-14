using FluentValidation;
using MediatR;
using SmartPool.Application.Common.Time;
using SmartPool.Application.Features.AccessControlPool.Contracts;
using SmartPool.Application.Interfaces.Repositories;

namespace SmartPool.Application.Features.ManageTickets.Ticket.Commands.UpdateTicketCode;

public class UpdateTicketCodeHandler : IRequestHandler<UpdateTicketCodeCommand, UpdateTicketCodeResponse>
{
    private readonly ITicketOrderOperations _ticketOrderOperations;
    private readonly IValidator<UpdateTicketCodeCommand>? _validator;
    private readonly TimeProvider _timeProvider;

    public UpdateTicketCodeHandler(
        ITicketOrderOperations ticketOrderOperations,
        IValidator<UpdateTicketCodeCommand>? validator = null,
        TimeProvider? timeProvider = null)
    {
        _ticketOrderOperations = ticketOrderOperations;
        _validator = validator;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<UpdateTicketCodeResponse> Handle(UpdateTicketCodeCommand request, CancellationToken cancellationToken)
    {
        if (_validator is not null)
        {
            var validation = await _validator.ValidateAsync(request, cancellationToken);
            if (!validation.IsValid)
                return Fail(validation.Errors.First().ErrorMessage);
        }

        // 1. Tìm vé theo ID
        var ticket = await _ticketOrderOperations.GetTicketByIdAsync(request.TicketId, cancellationToken);
        if (ticket == null || ticket.IsDeleted == true)
            return Fail("Không tìm thấy vé.");

        // 2. Kiểm tra quyền sở hữu
        if (ticket.UserId != request.UserId)
            return Fail("Bạn không có quyền chỉnh sửa vé này.");

        // 3. Chỉ cho phép sửa khi vé đang ACTIVE và còn hiệu lực
        if (!PoolAccessValues.IsActive(ticket.Status))
            return Fail("Chỉ có thể chỉnh sửa mã khi vé đang ở trạng thái ACTIVE.");

        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        if (!VietnamTimeBoundary.HasNotExpired(ticket.ExpiryDate, utcNow))
            return Fail("Vé đã hết hạn, không thể chỉnh sửa mã.");

        if (ticket.RemainingEntries.HasValue && ticket.RemainingEntries.Value <= 0)
            return Fail("Vé đã hết lượt sử dụng, không thể chỉnh sửa mã.");

        // 4. Kiểm tra mã mới có trùng với vé đang còn hiệu lực khác không
        var duplicate = await _ticketOrderOperations.TicketCodeExistsAsync(
            request.Code,
            request.TicketId,
            cancellationToken);

        if (duplicate)
            return Fail("Mã này đã được dùng bởi vé khác. Vui lòng chọn mã khác.");

        // 5. Cập nhật mã
        ticket.QrCode = request.Code;
        ticket.UpdatedAt = utcNow;

        await _ticketOrderOperations.UpdateTicketAsync(ticket, cancellationToken);

        return new UpdateTicketCodeResponse
        {
            Success = true,
            Message = "Cập nhật mã vé thành công.",
            NewCode = ticket.QrCode
        };
    }

    private static UpdateTicketCodeResponse Fail(string message)
        => new() { Success = false, Message = message };
}
