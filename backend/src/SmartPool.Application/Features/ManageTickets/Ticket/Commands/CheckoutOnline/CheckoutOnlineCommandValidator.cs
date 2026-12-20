using FluentValidation;
using SmartPool.Application.Common.Helpers;

namespace SmartPool.Application.Features.ManageTickets.Ticket.Commands.CheckoutOnline
{
    public class CheckoutOnlineCommandValidator : AbstractValidator<CheckoutOnlineCommand>
    {
        public CheckoutOnlineCommandValidator()
        {
            RuleFor(x => x.Items)
                .NotEmpty().WithMessage("Giỏ hàng không được để trống.");

            RuleForEach(x => x.Items).ChildRules(item =>
            {
                item.RuleFor(i => i.TicketTypeId).NotEmpty().WithMessage("TicketTypeId không hợp lệ.");
                item.RuleFor(i => i.Quantity)
                    .InclusiveBetween(1, TicketValidityPolicy.MaxQuantityPerItem)
                    .WithMessage($"Số lượng mỗi loại vé phải từ 1 đến {TicketValidityPolicy.MaxQuantityPerItem} vé.");
                item.When(i => i.RequestedEntries.HasValue, () =>
                {
                    item.RuleFor(i => i.RequestedEntries!.Value)
                        .InclusiveBetween(1, TicketValidityPolicy.MaxEntriesPerTicket)
                        .WithMessage($"Số lượt vào bể mỗi vé phải từ 1 đến {TicketValidityPolicy.MaxEntriesPerTicket} lượt.");
                });
            });
        }
    }
}
