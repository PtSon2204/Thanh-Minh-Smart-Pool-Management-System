using FluentValidation;

namespace SmartPool.Application.Features.Notifications.Commands.SubmitCustomerContact;

public sealed class SubmitCustomerContactValidator : AbstractValidator<SubmitCustomerContactCommand>
{
    public SubmitCustomerContactValidator()
    {
        RuleFor(x => x.Name)
            .NotEmpty().WithMessage("Vui lòng nhập họ và tên.")
            .MaximumLength(100).WithMessage("Họ và tên tối đa 100 ký tự.");

        RuleFor(x => x.Email)
            .NotEmpty().WithMessage("Vui lòng nhập địa chỉ email.")
            .EmailAddress().WithMessage("Email không hợp lệ.")
            .MaximumLength(150).WithMessage("Email tối đa 150 ký tự.");

        RuleFor(x => x.Phone)
            .MaximumLength(25).WithMessage("Số điện thoại tối đa 25 ký tự.")
            .When(x => !string.IsNullOrWhiteSpace(x.Phone));

        RuleFor(x => x.Subject)
            .MaximumLength(100).WithMessage("Chủ đề tối đa 100 ký tự.")
            .When(x => !string.IsNullOrWhiteSpace(x.Subject));

        RuleFor(x => x.Message)
            .NotEmpty().WithMessage("Vui lòng nhập nội dung tin nhắn.")
            .MaximumLength(2000).WithMessage("Nội dung tin nhắn tối đa 2000 ký tự.");
    }
}
