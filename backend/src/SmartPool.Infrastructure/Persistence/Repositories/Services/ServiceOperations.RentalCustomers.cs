using System.Text.Json;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using SmartPool.Application.Features.ManageServices;
using SmartPool.Application.Features.ManageServices.Commands.CheckoutRental;
using SmartPool.Domain.Entities;
using SmartPool.Application.Common.Models;
using SmartPool.Application.Features.ManageServices.Queries.GetRentals;

namespace SmartPool.Infrastructure.Persistence.Repositories.Services;

public sealed partial class ServiceOperations
{
    private sealed record RentalCustomer(Guid? UserId, string Name, string Phone);

    private IQueryable<User> EligibleRentalCustomers() => _context.Users.AsNoTracking().Where(user =>
        user.IsDeleted != true && user.Status != null && EF.Functions.ILike(user.Status, "ACTIVE") &&
        user.Role != null && user.Role.IsDeleted != true && EF.Functions.ILike(user.Role.Name, "CUSTOMER"));

    public async Task<PagedResponse<RentalCustomerOption>> SearchRentalCustomersAsync(SearchRentalCustomersQuery query, CancellationToken ct)
    {
        await new SearchRentalCustomersValidator().ValidateAndThrowAsync(query, ct);
        var users = EligibleRentalCustomers();
        if (!string.IsNullOrWhiteSpace(query.SearchTerm))
        {
            var term = query.SearchTerm.Trim();
            users = users.Where(x => x.UserProfile != null && EF.Functions.ILike(x.UserProfile.FullName, $"%{term}%") ||
                x.Phone != null && x.Phone.Contains(term));
        }
        var total = await users.CountAsync(ct);
        var items = await users.OrderBy(x => x.UserProfile == null ? null : x.UserProfile.FullName).ThenBy(x => x.Id)
            .Skip((query.PageIndex - 1) * query.PageSize).Take(query.PageSize)
            .Select(x => new RentalCustomerOption(x.Id, x.UserProfile == null ? null : x.UserProfile.FullName, x.Phone)).ToListAsync(ct);
        return new() { Items = items, TotalCount = total, PageIndex = query.PageIndex, PageSize = query.PageSize };
    }

    public async Task<PagedResponse<AccountRentalItem>> GetAccountRentalsAsync(GetAccountRentalsQuery query, CancellationToken ct)
    {
        await new GetAccountRentalsValidator().ValidateAndThrowAsync(query, ct);
        if (!await _context.Users.AnyAsync(x => x.Id == query.UserId, ct))
            throw new KeyNotFoundException("Không tìm thấy người dùng.");
        var result = await GetGroupedRentalsAsync(new GetRentalsQuery
        { PageIndex = query.PageIndex, PageSize = query.PageSize, Status = query.Status, Date = query.Date }, ct, query.UserId);
        return new() { PageIndex = result.PageIndex, PageSize = result.PageSize, TotalCount = result.TotalCount,
            Items = result.Items.Select(x => new AccountRentalItem(x.OrderId, x.OrderId.ToString("D"), x.ProductId, x.ProductName,
                x.RentTime, x.ReturnTime, x.Quantity, x.OutstandingQuantity, x.ReturnedQuantity, x.DamagedQuantity, x.LostQuantity,
                x.Status, x.OrderStatus, x.RentalFeeTotal, x.DepositAmount ?? 0)).ToList() };
    }

    private async Task<RentalCustomer> ResolveRentalCustomerAsync(CheckoutRentalCommand command, CancellationToken ct)
    {
        var name = command.CustomerName;
        var phone = command.CustomerPhone;
        if (command.CustomerType == "REGISTERED")
        {
            await _context.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT id FROM smart_pool.users WHERE id = {command.CustomerUserId} FOR SHARE", ct);
            var customer = await EligibleRentalCustomers().Where(user => user.Id == command.CustomerUserId)
                .Select(user => new { Name = user.UserProfile == null ? null : user.UserProfile.FullName, user.Phone })
                .SingleOrDefaultAsync(ct) ?? throw new KeyNotFoundException("Không tìm thấy tài khoản khách hàng đang hoạt động.");
            if (!string.IsNullOrWhiteSpace(customer.Name)) name = customer.Name;
            if (!string.IsNullOrWhiteSpace(customer.Phone)) phone = customer.Phone;
        }
        var resolved = new RentalCustomer(command.CustomerUserId, name?.Trim() ?? "", phone?.Trim() ?? "");
        // Reuse the existing walk-in final name/phone rules, including Vietnamese phone validation.
        await new CheckoutRentalValidator().ValidateAndThrowAsync(new CheckoutRentalCommand
        {
            RequestId = command.RequestId, OperatorId = command.OperatorId, CollectionConfirmed = true,
            CustomerName = resolved.Name, CustomerPhone = resolved.Phone, Items = command.Items
        }, ct);
        return resolved;
    }

    private static string CustomerRentalInputHash(CheckoutRentalCommand command, string method) => RentalRequestHash(new
    {
        Version = 2, Method = method, command.OperatorId, CustomerType = command.CustomerType ?? "WALK_IN",
        command.CustomerUserId, CustomerName = command.CustomerName?.Trim() ?? "", CustomerPhone = command.CustomerPhone?.Trim() ?? "",
        command.CollectionConfirmed,
        Items = command.Items.OrderBy(x => x.ProductId).Select(x => new { x.ProductId, x.Quantity, x.ExpectedUnitPrice }).ToArray()
    });

    private static string CustomerRentalHash(string inputHash, RentalCustomer customer) => RentalRequestHash(new
    {
        Version = 2, InputHash = inputHash, CustomerType = customer.UserId.HasValue ? "REGISTERED" : "WALK_IN",
        CustomerUserId = customer.UserId, CustomerName = customer.Name, CustomerPhone = customer.Phone
    });

    private static string LegacyRentalCashHash(CheckoutRentalCommand command) => RentalRequestHash(new
    {
        Operation = "Collection", command.OperatorId, CustomerName = command.CustomerName?.Trim(), CustomerPhone = command.CustomerPhone?.Trim(),
        command.CollectionConfirmed,
        Items = command.Items.OrderBy(x => x.ProductId).Select(x => new { x.ProductId, x.Quantity, x.ExpectedUnitPrice }).ToArray()
    });

    private static string LegacyRentalQrHash(CheckoutRentalCommand command) => RentalRequestHash(new
    {
        Method = "TRANSFER", command.OperatorId, CustomerName = command.CustomerName?.Trim(), CustomerPhone = command.CustomerPhone?.Trim(),
        Items = command.Items.OrderBy(x => x.ProductId).Select(x => new { x.ProductId, x.Quantity, x.ExpectedUnitPrice }).ToArray()
    });

    private async Task<CheckoutRentalResponse?> ReplayCustomerRentalCashAsync(CheckoutRentalCommand command, string inputHash, CancellationToken ct)
    {
        var saved = await _context.RentalTransactions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == command.RequestId, ct);
        if (saved is null)
        {
            if (await _context.RentalPaymentIntents.AnyAsync(x => x.Id == command.RequestId, ct))
                throw new ServiceConflictException("Mã yêu cầu đã thuộc một giao dịch QR. Hãy tiếp tục giao dịch đã tạo.");
            return null;
        }
        if (saved.Kind != "Collection" || saved.PaymentId is null || saved.ConfirmedByUserId != command.OperatorId)
            throw new ServiceConflictException("Mã yêu cầu đã được sử dụng với thông tin khác. Không gửi lại thành một giao dịch mới.");
        var order = await _context.Orders.AsNoTracking().SingleAsync(x => x.Id == saved.OrderId, ct);
        var method = await _context.Payments.Where(x => x.Id == saved.PaymentId).Select(x => x.PaymentMethod).SingleAsync(ct);
        using var json = JsonDocument.Parse(saved.ResultJson);
        var hasInput = json.RootElement.TryGetProperty("_customerInputHash", out var storedInput);
        var matches = hasInput
            ? storedInput.GetString() == inputHash && saved.RequestHash == CustomerRentalHash(inputHash,
                new(order.UserId, order.CustomerName ?? "", order.CustomerPhone ?? "")) && method == "CASH"
            : command.CustomerUserId is null && order.UserId is null && (command.CustomerType is null or "WALK_IN") &&
                ((method == "CASH" && saved.RequestHash == RentalRequestHash(new { Method = "CASH", PayloadHash = LegacyRentalCashHash(command) })) ||
                 (method == "MANUAL" && saved.RequestHash == LegacyRentalCashHash(command)));
        if (!matches || order.UserId != command.CustomerUserId || saved.Kind != "Collection" || saved.ConfirmedByUserId != command.OperatorId)
            throw new ServiceConflictException("Mã yêu cầu đã được sử dụng với thông tin khác. Không gửi lại thành một giao dịch mới.");
        return JsonSerializer.Deserialize<CheckoutRentalResponse>(saved.ResultJson)
            ?? throw new InvalidOperationException("Saved rental outcome is invalid.");
    }
}
