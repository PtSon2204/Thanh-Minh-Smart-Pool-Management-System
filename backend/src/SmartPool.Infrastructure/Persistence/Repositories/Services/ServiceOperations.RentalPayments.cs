using System.Text.Json;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;
using SmartPool.Application.Features.ManageServices;
using SmartPool.Application.Features.ManageServices.Commands.CheckoutRental;
using SmartPool.Application.Features.ManageServices.Payments;
using SmartPool.Domain.Entities;

namespace SmartPool.Infrastructure.Persistence.Repositories.Services;

public sealed partial class ServiceOperations
{
    private sealed record RentalQrLine(Guid ProductId, string Name, int Quantity, decimal UnitPrice, string? CustomerInputHash = null);

    public async Task<RentalPaymentStatusResponse> CreateQrAsync(CreateRentalQrCommand command, CancellationToken cancellationToken)
    {
        var checkout = new CheckoutRentalCommand
        {
            RequestId = command.RequestId, OperatorId = command.OperatorId, CustomerName = command.CustomerName,
            CustomerPhone = command.CustomerPhone, Items = command.Items, CollectionConfirmed = true,
            CustomerType = command.CustomerType, CustomerUserId = command.CustomerUserId
        };
        await new CreateRentalQrValidator().ValidateAndThrowAsync(command, cancellationToken);
        var inputHash = CustomerRentalInputHash(checkout, "TRANSFER");
        await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
        await LockRentalRequestAsync(command.RequestId, cancellationToken);
        var existing = await _context.RentalPaymentIntents.AsNoTracking().SingleOrDefaultAsync(item => item.Id == command.RequestId, cancellationToken);
        if (existing is not null)
        {
            var orderSnapshot = await _context.Orders.AsNoTracking().SingleAsync(x => x.Id == existing.OrderId, cancellationToken);
            var storedInput = ReadRentalPaymentLines(existing).FirstOrDefault()?.CustomerInputHash;
            var matches = storedInput is not null
                ? storedInput == inputHash && existing.RequestHash == CustomerRentalHash(inputHash,
                    new(orderSnapshot.UserId, orderSnapshot.CustomerName ?? "", orderSnapshot.CustomerPhone ?? ""))
                : checkout.CustomerUserId is null && orderSnapshot.UserId is null && (checkout.CustomerType is null or "WALK_IN") &&
                    existing.RequestHash == LegacyRentalQrHash(checkout);
            if (!matches || orderSnapshot.UserId != command.CustomerUserId || existing.InitiatedByUserId != command.OperatorId)
                throw new ServiceConflictException("Mã yêu cầu đã được dùng với thông tin khác. Hãy tiếp tục giao dịch đã tạo.");
            var replay = await BuildRentalPaymentStatusAsync(existing, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return replay;
        }
        if (await _context.RentalTransactions.AnyAsync(item => item.Id == command.RequestId, cancellationToken))
            throw new ServiceConflictException("Mã yêu cầu đã thuộc một giao dịch cho thuê khác.");
        var customer = await ResolveRentalCustomerAsync(checkout, cancellationToken);
        var hash = CustomerRentalHash(inputHash, customer);

        var lines = new List<RentalQrLine>();
        var now = _clock.GetUtcNow().UtcDateTime;
        foreach (var item in command.Items.OrderBy(item => item.ProductId))
        {
            var product = await _context.Products.FromSqlInterpolated($"SELECT * FROM smart_pool.products WHERE id = {item.ProductId} FOR UPDATE")
                .AsNoTracking().SingleOrDefaultAsync(cancellationToken)
                ?? throw new KeyNotFoundException("Không tìm thấy sản phẩm cho thuê.");
            EnsureRentalAvailability(product, item.Quantity);
            if (product.Price != item.ExpectedUnitPrice)
                throw new ServiceConflictException("Giá thuê đã thay đổi. Hãy lấy báo giá mới.");
            lines.Add(new(product.Id, product.Name, item.Quantity, product.Price, inputHash));
        }
        var fee = lines.Sum(line => line.UnitPrice * line.Quantity);
        var deposit = lines.Sum(line => line.Quantity) * RentalDepositPerUnit;
        if (!RentalPaymentPolicy.IsWholeVnd(fee + deposit))
            throw new ValidationException([new ValidationFailure("Items", "Tổng tiền QR phải là số nguyên VND. Không tự làm tròn báo giá.")]);

        var employeeExists = await _context.Employees.AnyAsync(item => item.UserId == command.OperatorId, cancellationToken);
        await _context.Database.ExecuteSqlRawAsync(
            "SELECT pg_advisory_xact_lock(hashtextextended('RentalPaymentReference', 0))", cancellationToken);
        var reference = $"RN{command.RequestId:N}"[..8].ToUpperInvariant();
        while (await _context.RentalPaymentIntents.AnyAsync(item => item.Reference == reference, cancellationToken))
            reference = $"RN{Guid.NewGuid():N}"[..8].ToUpperInvariant();
        var order = new Order
        {
            Id = Guid.NewGuid(), UserId = customer.UserId, EmployeeId = employeeExists ? command.OperatorId : null,
            CustomerName = customer.Name, CustomerPhone = customer.Phone,
            TotalAmount = fee, FinalAmount = fee, DiscountAmount = 0, Status = "RentalPending", IsDeleted = false,
            CreatedAt = now, UpdatedAt = now
        };
        var intent = new RentalPaymentIntent
        {
            Id = command.RequestId, OrderId = order.Id, RequestHash = hash, Reference = reference,
            Status = RentalPaymentPolicy.Pending, FeeAmount = fee, DepositAmount = deposit,
            LinesJson = JsonSerializer.Serialize(lines), InitiatedByUserId = command.OperatorId,
            CreatedAtUtc = now, ExpiresAtUtc = now.Add(RentalPaymentPolicy.Lifetime)
        };
        _context.Orders.Add(order);
        _context.RentalPaymentIntents.Add(intent);
        foreach (var line in lines)
        {
            await _context.Products.Where(item => item.Id == line.ProductId).ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.StockQuantity, item => item.StockQuantity - line.Quantity)
                .SetProperty(item => item.UpdatedAt, now), cancellationToken);
            _context.OrderDetails.Add(new OrderDetail
            {
                Id = Guid.NewGuid(), OrderId = order.Id, ItemType = "Product", ItemId = line.ProductId,
                Quantity = line.Quantity, UnitPrice = line.UnitPrice, CreatedAt = now
            });
            _context.InventoryLogs.Add(new InventoryLog
            {
                Id = Guid.NewGuid(), ProductId = line.ProductId, ChangeType = "RentalReservation", Quantity = -line.Quantity,
                Note = $"Rental QR reservation {intent.Id}", CreatedBy = command.OperatorId, CreatedAt = now
            });
        }
        await _context.SaveChangesAsync(cancellationToken);
        var response = await BuildRentalPaymentStatusAsync(intent, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return response;
    }

    private static List<RentalQrLine> ReadRentalPaymentLines(RentalPaymentIntent intent) =>
        JsonSerializer.Deserialize<List<RentalQrLine>>(intent.LinesJson)
        ?? throw new InvalidOperationException("Stored rental payment snapshot is invalid.");
}
