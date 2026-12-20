using System.Text.RegularExpressions;
using FluentValidation;
using SmartPool.Application.Common.Helpers;

namespace SmartPool.Application.Features.Notifications.Commands.SubmitCustomerContact;

public sealed class SubmitCustomerContactValidator : AbstractValidator<SubmitCustomerContactCommand>
{
    private static readonly Regex EmailPattern = new(
        @"^[A-Za-z0-9](?:[A-Za-z0-9._%+\-]*[A-Za-z0-9])?@[A-Za-z0-9](?:[A-Za-z0-9-]*[A-Za-z0-9])?(?:\.[A-Za-z0-9](?:[A-Za-z0-9-]*[A-Za-z0-9])?)+$",
        RegexOptions.Compiled);

    private static readonly Regex NamePattern = new(
        @"^[\p{L}\s.'-]+$",
        RegexOptions.Compiled);

    private static readonly Regex HasLetterPattern = new(
        @"\p{L}",
        RegexOptions.Compiled);

    public SubmitCustomerContactValidator()
    {
        RuleFor(x => x.Name)
            .Cascade(CascadeMode.Stop)
            .Must(v => !string.IsNullOrWhiteSpace(v)).WithMessage("Vui lòng nhập họ và tên.")
            .Must(v => v.Trim().Length is >= 2 and <= 100 && NamePattern.IsMatch(v.Trim()) && HasLetterPattern.IsMatch(v.Trim()))
            .WithMessage("Họ và tên không hợp lệ.");

        RuleFor(x => x.Email)
            .Cascade(CascadeMode.Stop)
            .Must(v => !string.IsNullOrWhiteSpace(v)).WithMessage("Vui lòng nhập email.")
            .Must(v => v.Trim().Length <= 150 && EmailPattern.IsMatch(v.Trim()) && !v.Trim().Contains(".."))
            .WithMessage("Email không hợp lệ.");

        RuleFor(x => x.Phone)
            .Cascade(CascadeMode.Stop)
            .Must(v => v!.Trim().Length <= 25 && Regex.IsMatch(Regex.Replace(v!.Trim(), @"\s+", ""), VietnameseMobilePhone.ValidationPattern))
            .WithMessage("Số điện thoại không hợp lệ.")
            .When(x => !string.IsNullOrWhiteSpace(x.Phone));

        RuleFor(x => x.Subject)
            .MaximumLength(100).WithMessage("Chủ đề không hợp lệ.")
            .When(x => !string.IsNullOrWhiteSpace(x.Subject));

        RuleFor(x => x.Message)
            .Cascade(CascadeMode.Stop)
            .Must(v => !string.IsNullOrWhiteSpace(v)).WithMessage("Vui lòng nhập nội dung tin nhắn.")
            .Must(v => v.Trim().Length is >= 10 and <= 2000)
            .WithMessage("Nội dung tin nhắn không hợp lệ.");
    }
}
