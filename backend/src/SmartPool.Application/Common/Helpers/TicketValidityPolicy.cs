using SmartPool.Domain.Enums;

namespace SmartPool.Application.Common.Helpers;

public static class TicketValidityPolicy
{
    public const int MaxEntriesPerTicket = 60;
    public const int MaxQuantityPerItem = 60;
    public const int MonthlyDurationDays = 30;
    public const int SingleEntryDurationDays = 1;
    public const int MultiEntryDurationDays = 90;
    public const decimal MaxOrderAmount = 500_000_000m;

    public static int? GetDurationDays(TicketCategoryEnum category, int? totalEntries = null)
    {
        switch (category)
        {
            case TicketCategoryEnum.VE_THANG:
                return MonthlyDurationDays;

            case TicketCategoryEnum.VE_LUOT:
                return (totalEntries.HasValue && totalEntries.Value > 1) ? MultiEntryDurationDays : SingleEntryDurationDays;

            default:
                throw new ArgumentOutOfRangeException(nameof(category), "Phân loại vé không hợp lệ.");
        }
    }

    public static DateTime? GetExpiryDate(DateTime purchasedAt, string? category, int? totalEntries = null)
    {
        switch (category)
        {
            case nameof(TicketCategoryEnum.VE_THANG):
                return purchasedAt.AddDays(MonthlyDurationDays);

            case nameof(TicketCategoryEnum.VE_LUOT):
                return (totalEntries.HasValue && totalEntries.Value > 1)
                    ? purchasedAt.AddDays(MultiEntryDurationDays)
                    : purchasedAt.AddHours(24);

            default:
                throw new ArgumentOutOfRangeException(nameof(category), "Phân loại vé không hợp lệ.");
        }
    }

    public static void ValidatePurchaseQuantityAndEntries(int quantity, int? requestedEntries, bool isVeLuot)
    {
        if (quantity > MaxQuantityPerItem)
            throw new ArgumentException($"Số lượng mỗi loại vé không được vượt quá {MaxQuantityPerItem} vé.");

        if (isVeLuot && requestedEntries.HasValue &&
            (requestedEntries.Value < 1 || requestedEntries.Value > MaxEntriesPerTicket))
        {
            throw new ArgumentException($"Số lượt vào bể mỗi vé phải từ 1 đến {MaxEntriesPerTicket} lượt.");
        }
    }

    public static decimal AddToOrderTotal(decimal currentTotal, decimal unitPrice, int priceMultiplier, int quantity)
    {
        try
        {
            var lineTotal = checked(unitPrice * priceMultiplier * quantity);
            var nextTotal = checked(currentTotal + lineTotal);
            if (nextTotal > MaxOrderAmount)
                throw new ArgumentException(
                    $"Tổng giá trị đơn hàng vượt quá giới hạn thanh toán cho phép ({MaxOrderAmount:N0}đ). Vui lòng giảm số lượng vé hoặc số lượt.");
            return nextTotal;
        }
        catch (OverflowException)
        {
            throw new ArgumentException(
                $"Tổng giá trị đơn hàng vượt quá giới hạn thanh toán cho phép ({MaxOrderAmount:N0}đ). Vui lòng giảm số lượng vé hoặc số lượt.");
        }
    }
}
