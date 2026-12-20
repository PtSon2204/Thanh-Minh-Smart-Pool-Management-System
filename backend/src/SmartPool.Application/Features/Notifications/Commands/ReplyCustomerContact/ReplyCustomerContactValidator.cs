using FluentValidation;

namespace SmartPool.Application.Features.Notifications.Commands.ReplyCustomerContact;

public sealed class ReplyCustomerContactValidator : AbstractValidator<ReplyCustomerContactCommand>
{
    public ReplyCustomerContactValidator()
    {
        RuleFor(x => x.NotificationId)
            .NotEmpty().WithMessage("Mã liên hệ không hợp lệ.");

        RuleFor(x => x.ReplyMessage)
            .NotEmpty().WithMessage("Vui lòng nhập nội dung phản hồi.")
            .MaximumLength(2000).WithMessage("Nội dung phản hồi tối đa 2000 ký tự.");

        RuleFor(x => x.Subject)
            .MaximumLength(200).WithMessage("Tiêu đề email tối đa 200 ký tự.")
            .When(x => !string.IsNullOrWhiteSpace(x.Subject));
    }
}
