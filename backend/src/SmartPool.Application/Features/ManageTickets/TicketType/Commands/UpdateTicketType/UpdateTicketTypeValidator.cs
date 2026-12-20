using FluentValidation;
using SmartPool.Application.Common.Helpers;
using SmartPool.Application.Interfaces.Repositories;
using SmartPool.Domain.Enums;

namespace SmartPool.Application.Features.ManageTickets.TicketType.Commands.UpdateTicketType
{
    public class UpdateTicketTypeValidator : AbstractValidator<UpdateTicketTypeCommand>
    {
        public UpdateTicketTypeValidator(ITicketTypeOperations? operations = null)
        {
            RuleFor(x => x.Id)
                .NotEmpty().WithMessage("Id loại vé không được để trống.");

            RuleFor(x => x.Name)
                .NotEmpty().WithMessage("Tên loại vé không được để trống.")
                .MaximumLength(30).WithMessage("Tên loại vé không được vượt quá 30 ký tự.")
                .Matches(@"\A[\p{L}\p{M}\p{Nd} ()]+\z").WithMessage("Tên loại vé chỉ được chứa chữ, số, khoảng trắng và dấu ngoặc ().");

            if (operations != null)
            {
                RuleFor(x => x.Name)
                    .MustAsync(async (command, name, cancellationToken) =>
                    {
                        if (string.IsNullOrWhiteSpace(name)) return true;
                        var exists = await operations.ExistsByNameAsync(name, command.Id, cancellationToken);
                        return !exists;
                    })
                    .WithMessage("Tên loại vé đã tồn tại trong hệ thống.");
            }

            RuleFor(x => x.TicketCategory)
                .IsInEnum().WithMessage("Phân loại vé không hợp lệ.");

            RuleFor(x => x.Price)
                .GreaterThan(0).WithMessage("Giá vé phải lớn hơn 0.");

            RuleFor(x => x.TotalEntries)
                .InclusiveBetween(1, TicketValidityPolicy.MaxEntriesPerTicket)
                .When(x => x.TicketCategory == TicketCategoryEnum.VE_LUOT && x.TotalEntries.HasValue)
                .WithMessage($"Số lượt vào bể phải từ 1 đến {TicketValidityPolicy.MaxEntriesPerTicket} lượt.");

            RuleFor(x => x.DurationDays)
                .Must((command, days) => !days.HasValue || days == TicketValidityPolicy.GetDurationDays(command.TicketCategory, command.TotalEntries))
                .When(x => Enum.IsDefined(x.TicketCategory))
                .WithMessage($"Vé tháng có hiệu lực {TicketValidityPolicy.MonthlyDurationDays} ngày; vé 1 lượt có hiệu lực 24 giờ; vé nhiều lượt có hiệu lực tối đa {TicketValidityPolicy.MultiEntryDurationDays} ngày (3 tháng). Không được tùy chỉnh thời hạn.");
        }
    }
}
