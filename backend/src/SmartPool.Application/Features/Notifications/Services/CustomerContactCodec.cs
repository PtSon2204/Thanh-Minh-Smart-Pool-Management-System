using System.Text.Json;
using SmartPool.Application.Features.Notifications.Models;
using SmartPool.Domain.Entities;

namespace SmartPool.Application.Features.Notifications.Services;

/// <summary>
/// Serializes and parses customer contact inquiries stored inside Notification records
/// so customer contact workflows require no new database tables or schema changes.
/// </summary>
public static class CustomerContactCodec
{
    public const string PendingType = "CUSTOMER_CONTACT";
    public const string RepliedType = "CUSTOMER_CONTACT_REPLIED";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private static readonly Dictionary<string, string> TopicLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["dat-ve"] = "Đặt vé bơi / Mua vé tháng",
        ["hoc-boi"] = "Đăng ký lớp học bơi",
        ["gop-y"] = "Góp ý chất lượng dịch vụ",
        ["khac"] = "Chủ đề khác"
    };

    public sealed class ContactPayload
    {
        public string Name { get; set; } = string.Empty;
        public string Email { get; set; } = string.Empty;
        public string Phone { get; set; } = string.Empty;
        public string SubjectCode { get; set; } = string.Empty;
        public string SubjectLabel { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
        public string? ReplyMessage { get; set; }
        public DateTime? RepliedAt { get; set; }
        public string? RepliedBy { get; set; }
    }

    public static bool IsCustomerContactType(string? type)
        => string.Equals(type, PendingType, StringComparison.OrdinalIgnoreCase)
           || string.Equals(type, RepliedType, StringComparison.OrdinalIgnoreCase);

    public static string ResolveSubjectLabel(string? subjectCode)
    {
        var trimmed = subjectCode?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmed)) return "Liên hệ tư vấn";
        return TopicLabels.TryGetValue(trimmed, out var label) ? label : trimmed;
    }

    public static string BuildNotificationTitle(string subjectLabel, string customerName)
    {
        var raw = $"[Liên hệ] {subjectLabel} - {customerName}".Trim();
        return raw.Length <= 255 ? raw : raw[..252] + "...";
    }

    public static string Serialize(ContactPayload payload)
        => JsonSerializer.Serialize(payload, JsonOptions);

    public static ContactPayload? TryDeserialize(string? content)
    {
        if (string.IsNullOrWhiteSpace(content)) return null;
        var trimmed = content.TrimStart();
        if (!trimmed.StartsWith('{')) return null;

        try
        {
            return JsonSerializer.Deserialize<ContactPayload>(trimmed, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string FormatDisplayContent(string? rawContent)
    {
        var payload = TryDeserialize(rawContent);
        if (payload == null) return rawContent ?? string.Empty;

        var contactInfo = string.IsNullOrWhiteSpace(payload.Phone)
            ? $"{payload.Name} ({payload.Email})"
            : $"{payload.Name} ({payload.Email} - {payload.Phone})";

        var summary = $"Khách hàng: {contactInfo}\nChủ đề: {payload.SubjectLabel}\nNội dung: {payload.Message}";
        if (!string.IsNullOrWhiteSpace(payload.ReplyMessage))
        {
            summary += $"\nPhản hồi ({payload.RepliedBy ?? "Ban quản lý"}): {payload.ReplyMessage}";
        }
        return summary;
    }

    public static CustomerContactItemDto ToDto(Notification notification)
    {
        var payload = TryDeserialize(notification.Content);
        var isReplied = string.Equals(notification.Type, RepliedType, StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrWhiteSpace(payload?.ReplyMessage);

        if (payload == null)
        {
            return new CustomerContactItemDto
            {
                Id = notification.Id,
                SubjectLabel = notification.Title,
                Message = notification.Content,
                CreatedAt = notification.CreatedAt,
                IsReplied = isReplied
            };
        }

        return new CustomerContactItemDto
        {
            Id = notification.Id,
            Name = payload.Name,
            Email = payload.Email,
            Phone = payload.Phone,
            SubjectCode = payload.SubjectCode,
            SubjectLabel = string.IsNullOrWhiteSpace(payload.SubjectLabel)
                ? ResolveSubjectLabel(payload.SubjectCode)
                : payload.SubjectLabel,
            Message = payload.Message,
            CreatedAt = notification.CreatedAt,
            IsReplied = isReplied,
            ReplyMessage = payload.ReplyMessage,
            RepliedAt = payload.RepliedAt,
            RepliedBy = payload.RepliedBy
        };
    }
}
