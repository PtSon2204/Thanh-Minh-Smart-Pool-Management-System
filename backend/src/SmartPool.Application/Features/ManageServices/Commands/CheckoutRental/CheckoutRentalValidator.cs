using FluentValidation;
using SmartPool.Application.Common.Helpers;

namespace SmartPool.Application.Features.ManageServices.Commands.CheckoutRental
{
    public sealed class CheckoutRentalValidator : AbstractValidator<CheckoutRentalCommand>
    {
        public CheckoutRentalValidator()
        {
            RuleFor(command => command.OperatorId).NotEmpty().WithMessage("Mã nhân viên không hợp lệ.");
            RuleFor(command => command.RequestId).NotEmpty();
            RuleFor(command => command.CollectionConfirmed).Equal(true).WithMessage("Xác nhận đã thu đủ phí thuê và tiền cọc.");
            RuleFor(command => command.CustomerType).Must(type => type is null or "WALK_IN" or "REGISTERED");
            RuleFor(command => command.CustomerUserId).NotEmpty().When(command => command.CustomerType == "REGISTERED");
            RuleFor(command => command.CustomerUserId).Null().When(command => command.CustomerType != "REGISTERED");
            When(command => command.CustomerType != "REGISTERED", () => {
            RuleFor(command => command.CustomerName).NotEmpty().MaximumLength(255).WithMessage("Nhập tên khách hàng hợp lệ.");
            RuleFor(command => command.CustomerPhone)
                .Cascade(CascadeMode.Stop)
                .NotEmpty().WithMessage("Nhập số điện thoại khách hàng.")
                .MaximumLength(20).WithMessage("Số điện thoại không vượt quá 20 ký tự.")
                .Matches(VietnameseMobilePhone.ValidationPattern)
                .WithMessage("Nhập số di động Việt Nam, bắt đầu bằng 0 hoặc +84.");
            });
            RuleFor(command => command.Items).NotNull().NotEmpty();
            RuleFor(command => command.Items).Must(items => items is null || (items.Count <= 20 && items.All(item => item is not null) && items.Sum(item => (long)item.Quantity) <= 100 && items.Select(item => item.ProductId).Distinct().Count() == items.Count))
                .WithMessage("Chọn các sản phẩm khác nhau, tối đa 100 đơn vị mỗi đơn.");
            When(command => command.Items is not null && command.Items.All(item => item is not null), () =>
                RuleForEach(command => command.Items).ChildRules(line =>
                {
                    line.RuleFor(item => item.ProductId).NotEmpty();
                    line.RuleFor(item => item.Quantity).InclusiveBetween(1, 100);
                    line.RuleFor(item => item.ExpectedUnitPrice).GreaterThanOrEqualTo(0);
                }));
        }
    }
}
