using SmartPool.Application.Interfaces.Repositories;

namespace SmartPool.Application.Features.AccessControlPool.Helpers;

/// <summary>
/// Kiểm tra trạng thái tạm đóng cửa bảo trì của bể bơi trước khi thực hiện giao dịch vé hoặc nhận khách.
/// </summary>
public static class PoolMaintenanceGuard
{
    public const string MaintenanceStatus = "Maintenance";
    public const string OperatingStatus = "Operating";
    public const string DefaultMaintenanceReason = "Bể bơi tạm dừng hoạt động để bảo trì thiết bị an toàn.";

    public static bool IsMaintenance(string? operationalStatus)
        => string.Equals(operationalStatus?.Trim(), MaintenanceStatus, StringComparison.OrdinalIgnoreCase);

    public static string NormalizeReason(string? reason)
        => string.IsNullOrWhiteSpace(reason) ? DefaultMaintenanceReason : reason.Trim();

    public static async Task EnsureOperatingAsync(
        IPoolOperationalConfigOperations? operations,
        string blockedActionMessage,
        CancellationToken cancellationToken)
    {
        if (operations is null)
            return;

        var config = await operations.GetAsync(cancellationToken);
        if (config is null || !IsMaintenance(config.OperationalStatus))
            return;

        var reason = NormalizeReason(config.StatusReason);
        throw new InvalidOperationException($"Bể bơi đang tạm đóng cửa ({reason}). {blockedActionMessage}");
    }
}
