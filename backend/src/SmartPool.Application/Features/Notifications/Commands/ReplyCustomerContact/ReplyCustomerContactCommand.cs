using MediatR;
using SmartPool.Application.Features.Notifications.Models;

namespace SmartPool.Application.Features.Notifications.Commands.ReplyCustomerContact;

public sealed record ReplyCustomerContactCommand : IRequest<ReplyCustomerContactResult>
{
    public Guid NotificationId { get; init; }
    public string? Subject { get; init; }
    public string ReplyMessage { get; init; } = string.Empty;
    public string? RepliedByName { get; init; }
}

public sealed class ReplyCustomerContactResult
{
    public bool Success { get; set; }
    public string Message { get; set; } = string.Empty;
    public string EmailStatus { get; set; } = string.Empty;
    public string? HtmlBody { get; set; }
    public CustomerContactItemDto? Contact { get; set; }
}
