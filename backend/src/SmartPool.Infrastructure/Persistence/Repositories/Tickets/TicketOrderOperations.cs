using Microsoft.EntityFrameworkCore;
using Npgsql;
using SmartPool.Application.Features.AccessControlPool.Contracts;
using SmartPool.Application.Interfaces.Repositories;
using SmartPool.Domain.Entities;
using SmartPool.Infrastructure.Persistence.DbContext;

namespace SmartPool.Infrastructure.Persistence.Repositories.Tickets;

public sealed class TicketOrderOperations(SmartPoolDbContext db, TimeProvider? timeProvider = null) : ITicketOrderOperations
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    public async Task CreateOrderAsync(Order order, IEnumerable<OrderDetail> details, Payment payment, CancellationToken cancellationToken)
    {
        var existingTx = db.Database.CurrentTransaction;
        await using var tx = existingTx == null ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await db.Orders.AddAsync(order, cancellationToken);
        await db.OrderDetails.AddRangeAsync(details, cancellationToken);
        await db.Payments.AddAsync(payment, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        if (tx != null) await tx.CommitAsync(cancellationToken);
    }

    public async Task CreateOfflineSaleAsync(Order order, IEnumerable<OrderDetail> details, Payment payment, IEnumerable<Ticket> tickets, CancellationToken cancellationToken)
    {
        var existingTx = db.Database.CurrentTransaction;
        await using var tx = existingTx == null ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await db.Orders.AddAsync(order, cancellationToken);
        await db.OrderDetails.AddRangeAsync(details, cancellationToken);
        await db.Payments.AddAsync(payment, cancellationToken);
        var ticketList = tickets.ToList();
        if (ticketList.Count > 0)
        {
            await db.Tickets.AddRangeAsync(ticketList, cancellationToken);
        }
        await db.SaveChangesAsync(cancellationToken);
        if (tx != null) await tx.CommitAsync(cancellationToken);
    }

    public async Task<Order?> GetOrderByIdAsync(Guid id, CancellationToken cancellationToken)
    {
        return await db.Orders.FirstOrDefaultAsync(o => o.Id == id && o.IsDeleted != true, cancellationToken);
    }

    public async Task<List<Order>> GetOrdersByIdsAsync(IEnumerable<Guid> ids, CancellationToken cancellationToken)
    {
        var idList = ids.ToList();
        return await db.Orders.AsNoTracking()
            .Where(o => idList.Contains(o.Id) && o.IsDeleted != true && o.Status != null && o.Status.ToUpper() == "COMPLETED")
            .ToListAsync(cancellationToken);
    }

    public async Task UpdateOrderAsync(Order order, CancellationToken cancellationToken)
    {
        db.Orders.Update(order);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task SaveChangesAsync(CancellationToken cancellationToken)
    {
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<List<OrderDetail>> GetTicketOrderDetailsByOrderIdsAsync(IEnumerable<Guid> orderIds, CancellationToken cancellationToken)
    {
        var idList = orderIds.ToList();
        return await db.OrderDetails.AsNoTracking()
            .Where(d => idList.Contains(d.OrderId) && d.ItemType.ToUpper() == "TICKET")
            .ToListAsync(cancellationToken);
    }

    public async Task<Payment?> GetPaymentByTransactionRefAsync(string transactionRef, CancellationToken cancellationToken)
    {
        return await db.Payments.FirstOrDefaultAsync(p => p.TransactionRef == transactionRef, cancellationToken);
    }

    public async Task<Payment?> GetPaymentByOrderAndRefAsync(Guid orderId, string transactionRef, CancellationToken cancellationToken)
    {
        return await db.Payments.FirstOrDefaultAsync(p => p.OrderId == orderId && p.TransactionRef == transactionRef, cancellationToken);
    }

    public async Task<List<Payment>> GetPaymentsByOrderIdAsync(Guid orderId, CancellationToken cancellationToken)
    {
        return await db.Payments.Where(p => p.OrderId == orderId).ToListAsync(cancellationToken);
    }

    public async Task<List<Payment>> GetCompletedPaymentsByOrderIdAsync(Guid orderId, Guid? excludePaymentId, CancellationToken cancellationToken)
    {
        return await db.Payments
            .Where(p => p.OrderId == orderId && p.Id != excludePaymentId && p.Status == "COMPLETED")
            .ToListAsync(cancellationToken);
    }

    public async Task<List<Payment>> GetDailySalesPaymentsAsync(DateTime startUtc, DateTime endUtc, CancellationToken cancellationToken)
    {
        return await db.Payments.AsNoTracking()
            .Where(p => p.Status != null && p.Status.ToUpper() == "COMPLETED" && p.PaymentTime >= startUtc && p.PaymentTime < endUtc)
            .ToListAsync(cancellationToken);
    }

    public async Task<List<Payment>> GetPaymentsByOrderIdsAsync(IEnumerable<Guid> orderIds, CancellationToken cancellationToken)
    {
        var idList = orderIds.ToList();
        return await db.Payments.AsNoTracking()
            .Where(p => idList.Contains(p.OrderId) && p.Status != null && p.Status.ToUpper() == "COMPLETED")
            .ToListAsync(cancellationToken);
    }

    public async Task AddPaymentAsync(Payment payment, CancellationToken cancellationToken)
    {
        await db.Payments.AddAsync(payment, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task UpdatePaymentAsync(Payment payment, CancellationToken cancellationToken)
    {
        db.Payments.Update(payment);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task SaveIncomingPaymentAsync(Payment? payment, CancellationToken cancellationToken)
    {
        if (payment != null)
        {
            await db.Payments.AddAsync(payment, cancellationToken);
        }
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task UpdateOrderWithPaymentAsync(Order order, Payment? payment, CancellationToken cancellationToken)
    {
        if (payment != null)
        {
            await db.Payments.AddAsync(payment, cancellationToken);
        }
        db.Orders.Update(order);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task ConfirmOrderAndAddTicketsAsync(Order order, Payment pendingPayment, Payment? bankPayment, IEnumerable<Ticket> tickets, CancellationToken cancellationToken)
    {
        var existingTx = db.Database.CurrentTransaction;
        await using var tx = existingTx == null ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        if (bankPayment != null)
        {
            await db.Payments.AddAsync(bankPayment, cancellationToken);
        }
        db.Payments.Update(pendingPayment);
        db.Orders.Update(order);
        var ticketList = tickets.ToList();
        if (ticketList.Count > 0)
        {
            await db.Tickets.AddRangeAsync(ticketList, cancellationToken);
        }
        await db.SaveChangesAsync(cancellationToken);
        if (tx != null) await tx.CommitAsync(cancellationToken);
    }

    public async Task<Ticket?> GetTicketByIdAsync(Guid id, CancellationToken cancellationToken)
    {
        return await db.Tickets.FirstOrDefaultAsync(t => t.Id == id, cancellationToken);
    }

    public async Task<bool> TicketCodeExistsAsync(string code, Guid? excludeTicketId, CancellationToken cancellationToken)
    {
        var query = db.Tickets.AsNoTracking()
            .Where(t => t.QrCode == code
                && t.IsDeleted != true
                && t.Status != null
                && t.Status.ToLower() == "active");

        if (excludeTicketId.HasValue)
        {
            var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
            return await query.AnyAsync(
                t => t.Id != excludeTicketId.Value
                    && (t.ExpiryDate == null || t.ExpiryDate > utcNow)
                    && (!t.RemainingEntries.HasValue || t.RemainingEntries.Value > 0),
                cancellationToken);
        }

        return await query.AnyAsync(cancellationToken);
    }

    public async Task<List<Ticket>> GetTicketsByUserIdAsync(Guid userId, CancellationToken cancellationToken)
    {
        return await db.Tickets.AsNoTracking()
            .Where(t => t.UserId == userId && t.IsDeleted != true)
            .ToListAsync(cancellationToken);
    }

    public async Task UpdateTicketAsync(Ticket ticket, CancellationToken cancellationToken)
    {
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var existingTx = db.Database.CurrentTransaction;
        await using var tx = existingTx == null && db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(cancellationToken)
            : null;

        // Giải phóng các vé đã hết hạn hoặc hết lượt nhưng trạng thái DB vẫn còn Active trước khi lưu vé mới
        // để partial unique index tickets_qr_code_active_key không bị xung đột thứ tự UPDATE trong EF Core.
        await db.Tickets
            .Where(t => t.Id != ticket.Id
                && t.QrCode == ticket.QrCode
                && t.IsDeleted != true
                && t.Status != null
                && t.Status.ToLower() == "active"
                && t.RemainingEntries != null
                && t.RemainingEntries <= 0)
            .ExecuteUpdateAsync(
                s => s.SetProperty(t => t.Status, PoolAccessValues.Used)
                    .SetProperty(t => t.UpdatedAt, utcNow),
                cancellationToken);

        await db.Tickets
            .Where(t => t.Id != ticket.Id
                && t.QrCode == ticket.QrCode
                && t.IsDeleted != true
                && t.Status != null
                && t.Status.ToLower() == "active"
                && t.ExpiryDate != null
                && t.ExpiryDate <= utcNow)
            .ExecuteUpdateAsync(
                s => s.SetProperty(t => t.Status, PoolAccessValues.Expired)
                    .SetProperty(t => t.UpdatedAt, utcNow),
                cancellationToken);

        db.Tickets.Update(ticket);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
            if (tx != null) await tx.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new InvalidOperationException("Mã này đã được dùng bởi vé khác. Vui lòng chọn mã khác.", ex);
        }
    }

    public async Task<List<EntryLog>> GetEntryLogsByTicketIdsAsync(IEnumerable<Guid> ticketIds, CancellationToken cancellationToken)
    {
        var idList = ticketIds.ToList();
        return await db.EntryLogs.AsNoTracking()
            .Where(e => e.TicketId.HasValue && idList.Contains(e.TicketId.Value))
            .ToListAsync(cancellationToken);
    }

    public async Task<List<EntryLog>> GetAllowedEntryLogsAsync(DateTime startUtc, DateTime endUtc, CancellationToken cancellationToken)
    {
        return await db.EntryLogs.AsNoTracking()
            .Where(e => e.TicketId.HasValue
                && e.ScanTime >= startUtc
                && e.ScanTime < endUtc
                && e.Status != null
                && e.Status.ToUpper() == "ALLOWED")
            .ToListAsync(cancellationToken);
    }
}
