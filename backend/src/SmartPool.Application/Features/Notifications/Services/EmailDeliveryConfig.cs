using Microsoft.Extensions.Configuration;

namespace SmartPool.Application.Features.Notifications.Services;

/// <summary>
/// Shared helper to determine whether outbound emails should run in simulated Dev Mode.
/// </summary>
public static class EmailDeliveryConfig
{
    public static bool IsMockMode(IConfiguration config)
    {
        var brevoApiKey = config["EmailSettings:BrevoApiKey"];
        var smtpUser = config["EmailSettings:Username"];
        var hasBrevo = !string.IsNullOrWhiteSpace(brevoApiKey);
        var hasSmtp = !string.IsNullOrWhiteSpace(smtpUser)
            && !smtpUser.Contains("placeholder", StringComparison.OrdinalIgnoreCase);
        return !hasBrevo && !hasSmtp;
    }
}
