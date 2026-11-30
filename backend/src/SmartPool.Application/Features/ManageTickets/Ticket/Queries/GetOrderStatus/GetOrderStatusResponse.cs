using System.Collections.Generic;
using SmartPool.Application.Features.ManageTickets.Ticket.DTOs;

namespace SmartPool.Application.Features.ManageTickets.Ticket.Queries.GetOrderStatus
{
    public class GetOrderStatusResponse
    {
        public string Status { get; set; } = string.Empty;
        public Guid OrderId { get; set; }
        public string TransactionRef { get; set; } = string.Empty;
        public decimal Subtotal { get; set; }
        public decimal DiscountAmount { get; set; }
        public decimal FinalAmount { get; set; }
        public DateTime? ExpiresAtUtc { get; set; }
        public DateTime ServerTimeUtc { get; set; }
        public List<OnlineOrderItemDto> Items { get; set; } = [];
        public List<TicketInfo> Tickets { get; set; } = new List<TicketInfo>();

        /// <summary>Tổng số tiền đã nhận được từ các giao dịch chuyển khoản.</summary>
        public decimal PaidAmount { get; set; }

        /// <summary>Số tiền còn lại (= FinalAmount - PaidAmount).</summary>
        public decimal RemainingAmount { get; set; }
    }
}
