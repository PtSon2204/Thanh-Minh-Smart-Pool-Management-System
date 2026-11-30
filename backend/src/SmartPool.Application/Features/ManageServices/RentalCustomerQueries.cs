using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using SmartPool.Application.Common.Models;
using SmartPool.Application.Interfaces.Repositories;
using System.Text.Json.Serialization;

namespace SmartPool.Application.Features.ManageServices;

public sealed record RentalCustomerOption(Guid Id, string? Name, string? Phone);

public sealed class SearchRentalCustomersQuery : IRequest<PagedResponse<RentalCustomerOption>>
{
    public string? SearchTerm { get; set; }
    public int PageIndex { get; set; } = 1;
    public int PageSize { get; set; } = 20;
}

public sealed class GetAccountRentalsQuery : IRequest<PagedResponse<AccountRentalItem>>
{
    [BindNever, JsonIgnore] public Guid UserId { get; set; }
    public string? Status { get; set; }
    public DateOnly? Date { get; set; }
    public int PageIndex { get; set; } = 1;
    public int PageSize { get; set; } = 20;
}

public sealed record AccountRentalItem(Guid OrderId, string OrderCode, Guid ProductId, string ProductName,
    DateTime? RentTime, DateTime? ReturnTime, int Quantity, int OutstandingQuantity, int ReturnedQuantity,
    int DamagedQuantity, int LostQuantity, string Status, string? OrderStatus, decimal RentalFeeTotal, decimal DepositAmount);

public sealed class SearchRentalCustomersValidator : AbstractValidator<SearchRentalCustomersQuery>
{
    public SearchRentalCustomersValidator()
    {
        RuleFor(x => x.SearchTerm).MaximumLength(255);
        RuleFor(x => x.PageIndex).InclusiveBetween(1, int.MaxValue / 100);
        RuleFor(x => x.PageSize).InclusiveBetween(1, 100);
    }
}

public sealed class GetAccountRentalsValidator : AbstractValidator<GetAccountRentalsQuery>
{
    public GetAccountRentalsValidator()
    {
        RuleFor(x => x.UserId).NotEmpty();
        RuleFor(x => x.PageIndex).InclusiveBetween(1, int.MaxValue / 100);
        RuleFor(x => x.PageSize).InclusiveBetween(1, 100);
        RuleFor(x => x.Status).Must(value => value is null or "Renting" or "Returned" or "Completed" or "Resolved" or "Damaged" or "Lost");
    }
}

public sealed class SearchRentalCustomersHandler(IServiceOperations operations)
    : IRequestHandler<SearchRentalCustomersQuery, PagedResponse<RentalCustomerOption>>
{
    public Task<PagedResponse<RentalCustomerOption>> Handle(SearchRentalCustomersQuery request, CancellationToken ct) =>
        operations.SearchRentalCustomersAsync(request, ct);
}

public sealed class GetAccountRentalsHandler(IServiceOperations operations)
    : IRequestHandler<GetAccountRentalsQuery, PagedResponse<AccountRentalItem>>
{
    public Task<PagedResponse<AccountRentalItem>> Handle(GetAccountRentalsQuery request, CancellationToken ct) =>
        operations.GetAccountRentalsAsync(request, ct);
}
