using MediatR;
using SmartPool.Application.Features.Notifications.Models;

namespace SmartPool.Application.Features.Notifications.Queries.GetCustomerContacts;

public sealed record GetCustomerContactsQuery(
    int Page = 1,
    int PageSize = 20,
    string? Status = null) : IRequest<GetCustomerContactsResult>;

public sealed class GetCustomerContactsResult
{
    public List<CustomerContactItemDto> Items { get; set; } = new();
    public int TotalCount { get; set; }
    public int PendingCount { get; set; }
    public int RepliedCount { get; set; }
    public int Page { get; set; }
    public int PageSize { get; set; }
}
