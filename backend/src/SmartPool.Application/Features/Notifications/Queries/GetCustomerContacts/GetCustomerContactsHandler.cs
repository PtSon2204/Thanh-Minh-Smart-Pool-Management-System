using MediatR;
using SmartPool.Application.Interfaces.Repositories;

namespace SmartPool.Application.Features.Notifications.Queries.GetCustomerContacts;

public sealed class GetCustomerContactsHandler : IRequestHandler<GetCustomerContactsQuery, GetCustomerContactsResult>
{
    private readonly INotificationOperations _notificationOps;

    public GetCustomerContactsHandler(INotificationOperations notificationOps)
    {
        _notificationOps = notificationOps;
    }

    public Task<GetCustomerContactsResult> Handle(GetCustomerContactsQuery request, CancellationToken cancellationToken)
        => _notificationOps.GetCustomerContactsAsync(request, cancellationToken);
}
