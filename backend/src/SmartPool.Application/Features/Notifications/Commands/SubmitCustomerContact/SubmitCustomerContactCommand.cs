using MediatR;

namespace SmartPool.Application.Features.Notifications.Commands.SubmitCustomerContact;

public sealed record SubmitCustomerContactCommand : IRequest<SubmitCustomerContactResult>
{
    public string Name { get; init; } = string.Empty;
    public string Email { get; init; } = string.Empty;
    public string? Phone { get; init; }
    public string? Subject { get; init; }
    public string Message { get; init; } = string.Empty;
}

public sealed record SubmitCustomerContactResult(
    Guid Id,
    string Message,
    DateTime CreatedAt);
