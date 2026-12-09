using AutoMapper;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SmartPool.Application.Features.ManageServices.Payments;
using SmartPool.Application.Features.ManageServices;
using SmartPool.Application.Features.ManageServices.Commands.CheckoutRental;
using SmartPool.Application.Features.ManageServices.Commands.QuoteRental;
using SmartPool.Application.Features.ManageServices.Commands.ReturnRental;
using SmartPool.Application.Features.ManageServices.Commands.ReturnRentalQuantity;
using SmartPool.Domain.Entities;
using SmartPool.Infrastructure.Persistence.DbContext;
using SmartPool.Infrastructure.Persistence.Repositories.Services;

namespace SmartPool.IntegrationTests.ManageServices;

public sealed class RentalWorkflowIntegrationTests
{
    [Fact]
    public async Task NewFractionalCashPriceIsRejectedEvenWhenLineTotalIsWholeWithoutWrites()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var db = fixture.Context();
        await db.Products.Where(x => x.Id == fixture.FirstId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Price, 10000.5m));
        var request = fixture.Request(2);
        request.Items[0].ExpectedUnitPrice = 10000.5m;
        var orderCount = await db.Orders.CountAsync();
        var paymentCount = await db.Payments.CountAsync();
        var failure = await Assert.ThrowsAsync<ValidationException>(() =>
            fixture.Operations(db).CheckoutRentalAsync(request, default));
        Assert.Contains(failure.Errors, x => x.PropertyName == "Items[0].ExpectedUnitPrice");
        Assert.Equal(orderCount, await db.Orders.CountAsync());
        Assert.Equal(paymentCount, await db.Payments.CountAsync());
        Assert.False(await db.RentalTransactions.AnyAsync(x => x.Id == request.RequestId));
        Assert.False(await db.Rentals.AnyAsync(x => x.ProductId == fixture.FirstId));
        Assert.False(await db.InventoryLogs.AnyAsync(x => x.ProductId == fixture.FirstId));
        Assert.Equal(5, await db.Products.Where(x => x.Id == fixture.FirstId).Select(x => x.StockQuantity).SingleAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StoredFractionalCashRequestStillReplaysAndChangedBodyConflicts(bool manual)
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var db = fixture.Context();
        var request = fixture.Request(1);
        var operations = fixture.Operations(db);
        var result = await operations.CheckoutRentalAsync(request, default);
        // Model a pre-fix receipt without passing a new fractional collection through the fixed code.
        request.Items[0].ExpectedUnitPrice = 10000.5m;
        result.TotalAmount = result.FinalAmount = result.RentalFeeTotal = 10000.5m;
        result.TotalCollected = 30000.5m;
        result.Rentals[0].FeeAmount = 10000.5m;
        var oldHash = Hash(new { Operation = "Collection", request.OperatorId,
            CustomerName = request.CustomerName!.Trim(), CustomerPhone = request.CustomerPhone!.Trim(), request.CollectionConfirmed,
            Items = request.Items.OrderBy(x => x.ProductId).Select(x => new { x.ProductId, x.Quantity, x.ExpectedUnitPrice }).ToArray() });
        var savedHash = manual ? oldHash : Hash(new { Method = "CASH", PayloadHash = oldHash });
        var snapshot = System.Text.Json.JsonSerializer.Serialize(result);
        await db.RentalTransactions.Where(x => x.Id == request.RequestId).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.RequestHash, savedHash).SetProperty(x => x.ResultJson, snapshot)
            .SetProperty(x => x.FeeAmount, 10000.5m));
        await db.Payments.Where(x => x.OrderId == result.OrderId).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.PaymentMethod, manual ? "MANUAL" : "CASH").SetProperty(x => x.Amount, 10000.5m));
        await db.Orders.Where(x => x.Id == result.OrderId).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.TotalAmount, 10000.5m).SetProperty(x => x.FinalAmount, 10000.5m));
        await db.OrderDetails.Where(x => x.OrderId == result.OrderId).ExecuteUpdateAsync(s => s.SetProperty(x => x.UnitPrice, 10000.5m));
        await db.Rentals.Where(x => x.OrderId == result.OrderId).ExecuteUpdateAsync(s => s.SetProperty(x => x.FeeAmount, 10000.5m));
        db.ChangeTracker.Clear();

        var replay = await operations.CheckoutRentalAsync(request, default);
        Assert.Equal(result.OrderId, replay.OrderId);
        Assert.Equal(10000.5m, replay.RentalFeeTotal);
        Assert.Equal(snapshot, await db.RentalTransactions.Where(x => x.Id == request.RequestId).Select(x => x.ResultJson).SingleAsync());
        Assert.Equal(savedHash, await db.RentalTransactions.Where(x => x.Id == request.RequestId).Select(x => x.RequestHash).SingleAsync());
        Assert.Single(await db.Payments.Where(x => x.OrderId == result.OrderId).ToListAsync());
        Assert.Equal(4, await db.Products.Where(x => x.Id == fixture.FirstId).Select(x => x.StockQuantity).SingleAsync());
        request.Items[0].Quantity = 2;
        await Assert.ThrowsAsync<ServiceConflictException>(() => operations.CheckoutRentalAsync(request, default));
    }

    [Fact]
    public async Task R1_checkout_rejects_settlement_request_ids_and_missing_payment_receipts()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var db = fixture.Context();
        var operations = fixture.Operations(db);
        var checkout = fixture.Request(1);
        var issued = await operations.CheckoutRentalAsync(checkout, default);
        var settlement = new ReturnRentalQuantityCommand
        {
            RequestId = Guid.NewGuid(), OrderId = issued.OrderId, ProductId = fixture.FirstId,
            OperatorId = fixture.ActorId, RentalIds = [issued.Rentals[0].Id], SettlementConfirmed = true
        };
        var returned = await operations.ReturnRentalQuantityAsync(settlement, default);
        Assert.Equal(returned.RequestId, (await operations.ReturnRentalQuantityAsync(settlement, default)).RequestId);
        var collision = fixture.Request(1);
        collision.RequestId = settlement.RequestId;
        await Assert.ThrowsAsync<ServiceConflictException>(() => operations.CheckoutRentalAsync(collision, default));
        await db.RentalTransactions.Where(x => x.Id == checkout.RequestId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.PaymentId, (Guid?)null));
        await Assert.ThrowsAsync<ServiceConflictException>(() => operations.CheckoutRentalAsync(checkout, default));
        Assert.Single(await db.Orders.Where(x => x.Id == issued.OrderId).ToListAsync());
        Assert.Equal(5, await db.Products.Where(x => x.Id == fixture.FirstId).Select(x => x.StockQuantity).SingleAsync());
    }

    [Fact]
    public void R1_history_and_search_routes_keep_customer_and_admin_boundaries()
    {
        var me = typeof(SmartPool.API.Controllers.RentalsController).GetMethod("GetMyRentals")!;
        Assert.Contains(me.GetCustomAttributes(true), x => x is Microsoft.AspNetCore.Authorization.AuthorizeAttribute a && a.Roles == "CUSTOMER");
        Assert.DoesNotContain(me.GetCustomAttributes(true), x => x is SmartPool.API.Authorization.RequirePermissionAttribute);
        var search = typeof(SmartPool.API.Controllers.RentalsController).GetMethod("SearchCustomers")!;
        Assert.Contains(search.GetCustomAttributes(true), x => x is SmartPool.API.Authorization.RequirePermissionAttribute a && a.Policy == "permission:rentals:create");
        Assert.Contains(typeof(SmartPool.API.Controllers.UsersController).GetCustomAttributes(true), x =>
            x is Microsoft.AspNetCore.Authorization.AuthorizeAttribute a && a.Policy == SmartPool.API.Authorization.AuthorizationPolicies.AdminOnly);
        Assert.Contains(typeof(GetAccountRentalsQuery).GetProperty(nameof(GetAccountRentalsQuery.UserId))!.GetCustomAttributes(true),
            x => x is Microsoft.AspNetCore.Mvc.ModelBinding.BindNeverAttribute);
        var fields = typeof(AccountRentalItem).GetProperties().Select(x => x.Name).ToArray();
        Assert.DoesNotContain("ConfirmedByUserId", fields);
        Assert.DoesNotContain("OutstandingRentalIds", fields);
        Assert.DoesNotContain("Transactions", fields);
    }

    [Fact]
    public async Task R1_registered_cash_uses_snapshot_replays_after_profile_change_and_filters_history()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var db = fixture.Context();
        var firstCustomer = await fixture.AddCustomerAsync(db, "Registered QA", null);
        var secondCustomer = await fixture.AddCustomerAsync(db, "Registered QA", null);
        var request = fixture.Request(3);
        request.CustomerType = "REGISTERED";
        request.CustomerUserId = firstCustomer;
        var operations = fixture.Operations(db);
        var result = await operations.CheckoutRentalAsync(request, default);
        var order = await db.Orders.AsNoTracking().SingleAsync(x => x.Id == result.OrderId);
        Assert.Equal(firstCustomer, order.UserId);
        Assert.Equal("Registered QA", order.CustomerName);
        Assert.Equal(request.CustomerPhone, order.CustomerPhone);
        Assert.Null((await db.Users.SingleAsync(x => x.Id == firstCustomer)).Phone);
        var profile = await db.UserProfiles.SingleAsync(x => x.UserId == firstCustomer);
        profile.FullName = "New profile name";
        await db.SaveChangesAsync();
        var replay = await operations.CheckoutRentalAsync(request, default);
        Assert.Equal(result.OrderId, replay.OrderId);
        request.CustomerUserId = secondCustomer;
        await Assert.ThrowsAsync<ServiceConflictException>(() => operations.CheckoutRentalAsync(request, default));
        request.CustomerUserId = firstCustomer;
        await operations.ReturnRentalQuantityAsync(new ReturnRentalQuantityCommand
        {
            RequestId = Guid.NewGuid(), OrderId = result.OrderId, ProductId = fixture.FirstId, OperatorId = fixture.ActorId,
            RentalIds = [result.Rentals[0].Id], DamagedRentalIds = [result.Rentals[1].Id],
            Reason = "Partial resolution", SettlementConfirmed = true
        }, default);
        var otherRequest = fixture.Request(1);
        otherRequest.CustomerType = "REGISTERED";
        otherRequest.CustomerUserId = secondCustomer;
        var other = await operations.CheckoutRentalAsync(otherRequest, default);
        await operations.CheckoutRentalAsync(fixture.Request(1), default);
        var history = await operations.GetAccountRentalsAsync(new() { UserId = firstCustomer }, default);
        var item = Assert.Single(history.Items);
        Assert.Equal(result.OrderId, item.OrderId);
        Assert.Equal((3, 1, 1, 1, 0), (item.Quantity, item.OutstandingQuantity, item.ReturnedQuantity, item.DamagedQuantity, item.LostQuantity));
        Assert.Equal((30000m, 60000m), (item.RentalFeeTotal, item.DepositAmount));
        Assert.Equal(other.OrderId, Assert.Single((await operations.GetAccountRentalsAsync(new() { UserId = secondCustomer }, default)).Items).OrderId);
        Assert.Equal(3, await db.Orders.CountAsync(x => db.OrderDetails.Any(d => d.OrderId == x.Id && d.ItemId == fixture.FirstId)));
    }

    [Fact]
    public async Task R1_customer_validation_and_search_exclude_ineligible_accounts_without_profile_writes()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var db = fixture.Context();
        var customer = await fixture.AddCustomerAsync(db, "R1-search-eligible", null);
        var locked = await fixture.AddCustomerAsync(db, "R1-search-locked", null);
        (await db.Users.SingleAsync(x => x.Id == locked)).Status = "LOCKED";
        await db.SaveChangesAsync();
        var operations = fixture.Operations(db);
        var options = await operations.SearchRentalCustomersAsync(new() { SearchTerm = "R1-search" }, default);
        Assert.Equal(customer, Assert.Single(options.Items).Id);
        var request = fixture.Request(1);
        request.CustomerUserId = customer;
        await Assert.ThrowsAsync<ValidationException>(() => operations.CheckoutRentalAsync(request, default));
        request.CustomerType = "REGISTERED";
        request.CustomerUserId = locked;
        await Assert.ThrowsAsync<KeyNotFoundException>(() => operations.CheckoutRentalAsync(request, default));
        request.CustomerUserId = customer;
        request.CustomerPhone = null;
        await Assert.ThrowsAsync<ValidationException>(() => operations.CheckoutRentalAsync(request, default));
        Assert.Equal(5, await db.Products.Where(x => x.Id == fixture.FirstId).Select(x => x.StockQuantity).SingleAsync());
        var missingProfile = await fixture.AddCustomerAsync(db, "", null);
        request.CustomerUserId = missingProfile;
        request.CustomerName = "Missing field supplied";
        request.CustomerPhone = "0901234567";
        var completed = await operations.CheckoutRentalAsync(request, default);
        Assert.Equal("Missing field supplied", (await db.Orders.AsNoTracking().SingleAsync(x => x.Id == completed.OrderId)).CustomerName);
        Assert.Equal("", (await db.UserProfiles.SingleAsync(x => x.UserId == missingProfile)).FullName);
        Assert.Null((await db.Users.SingleAsync(x => x.Id == missingProfile)).Phone);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task R1_legacy_cash_replays_without_rehashing_or_linking_ownership(bool manual)
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var db = fixture.Context();
        var request = fixture.Request(1);
        var operations = fixture.Operations(db);
        var result = await operations.CheckoutRentalAsync(request, default);
        var oldHash = Hash(new { Operation = "Collection", request.OperatorId, CustomerName = request.CustomerName!.Trim(), CustomerPhone = request.CustomerPhone!.Trim(), request.CollectionConfirmed,
            Items = request.Items.OrderBy(x => x.ProductId).Select(x => new { x.ProductId, x.Quantity, x.ExpectedUnitPrice }).ToArray() });
        var expected = manual ? oldHash : Hash(new { Method = "CASH", PayloadHash = oldHash });
        var legacyResult = System.Text.Json.JsonSerializer.Serialize(result);
        await db.RentalTransactions.Where(x => x.Id == request.RequestId).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.RequestHash, expected).SetProperty(x => x.ResultJson, legacyResult));
        if (manual) await db.Payments.Where(x => x.OrderId == result.OrderId).ExecuteUpdateAsync(s => s.SetProperty(x => x.PaymentMethod, "MANUAL"));
        Assert.Equal(result.OrderId, (await operations.CheckoutRentalAsync(request, default)).OrderId);
        request.CustomerType = "REGISTERED";
        request.CustomerUserId = Guid.NewGuid();
        await Assert.ThrowsAsync<ServiceConflictException>(() => operations.CheckoutRentalAsync(request, default));
        Assert.Null((await db.Orders.AsNoTracking().SingleAsync(x => x.Id == result.OrderId)).UserId);
        Assert.Equal(expected, await db.RentalTransactions.Where(x => x.Id == request.RequestId).Select(x => x.RequestHash).SingleAsync());
        Assert.Equal(4, await db.Products.Where(x => x.Id == fixture.FirstId).Select(x => x.StockQuantity).SingleAsync());
    }

    private static string Hash(object value) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
        System.Text.Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(value))));

    [Fact]
    public async Task QuoteCalculatesFeesAndFixedDepositsWithoutIssuingStock()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var db = fixture.Context();
        var result = await fixture.Operations(db).QuoteRentalAsync(new QuoteRentalCommand
        {
            Items = [new() { ProductId = fixture.FirstId, Quantity = 2 }, new() { ProductId = fixture.SecondId, Quantity = 1 }]
        }, default);
        Assert.Equal(20000m, result.DepositPerUnit);
        Assert.Equal((35000m, 60000m, 95000m), (result.RentalFeeTotal, result.DepositTotal, result.TotalToCollect));
        Assert.Equal(5, await db.Products.Where(product => product.Id == fixture.FirstId).Select(product => product.StockQuantity).SingleAsync());
        Assert.False(await db.Rentals.AnyAsync(rental => rental.ProductId == fixture.FirstId || rental.ProductId == fixture.SecondId));
    }

    [Fact]
    public async Task UnavailableSecondLineRollsBackAllLinesAndCollection()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var db = fixture.Context();
        var request = fixture.Request();
        request.Items.Add(new() { ProductId = fixture.SecondId, Quantity = 5, ExpectedUnitPrice = 15000 });
        await Assert.ThrowsAsync<ServiceConflictException>(() => fixture.Operations(db).CheckoutRentalAsync(request, default));
        Assert.Equal(5, await db.Products.Where(product => product.Id == fixture.FirstId).Select(product => product.StockQuantity).SingleAsync());
        Assert.False(await db.Rentals.AnyAsync(rental => rental.ProductId == fixture.FirstId));
        Assert.False(await db.RentalTransactions.AnyAsync(item => item.Id == request.RequestId));
    }

    [Fact]
    public async Task RepeatedCollectionReplaysOneOutcomeAndChangedPayloadConflicts()
    {
        await using var fixture = await Fixture.CreateAsync();
        var request = fixture.Request();
        CheckoutRentalResponse first;
        await using (var db = fixture.Context()) first = await fixture.Operations(db).CheckoutRentalAsync(request, default);
        await using (var db = fixture.Context())
        {
            var replay = await fixture.Operations(db).CheckoutRentalAsync(request, default);
            Assert.Equal(first.OrderId, replay.OrderId);
            Assert.Equal((20000m, 40000m, 60000m), (first.RentalFeeTotal, first.DepositTotal, first.TotalCollected));
            Assert.All(first.Rentals, rental => Assert.Equal(20000m, rental.DepositAmount));
            Assert.Single(await db.RentalTransactions.Where(item => item.OrderId == first.OrderId).ToListAsync());
            var payment = await db.Payments.SingleAsync(item => item.OrderId == first.OrderId);
            Assert.Equal(20000m, payment.Amount);
            Assert.Equal("CASH", payment.PaymentMethod);
            Assert.Null((await db.Orders.AsNoTracking().SingleAsync(order => order.Id == first.OrderId)).UserId);
            request.CustomerName = "Different customer";
            await Assert.ThrowsAsync<ServiceConflictException>(() => fixture.Operations(db).CheckoutRentalAsync(request, default));
        }
    }

    [Fact]
    public async Task MixedResolutionRefundsOnlyNormalUnitsAndCompletesTheOrder()
    {
        await using var fixture = await Fixture.CreateAsync();
        CheckoutRentalResponse issue;
        await using (var db = fixture.Context()) issue = await fixture.Operations(db).CheckoutRentalAsync(fixture.Request(3), default);
        await using var context = fixture.Context();
        var request = new ReturnRentalQuantityCommand
        {
            RequestId = Guid.NewGuid(), OrderId = issue.OrderId, ProductId = fixture.FirstId, OperatorId = fixture.ActorId,
            RentalIds = [issue.Rentals[0].Id], DamagedRentalIds = [issue.Rentals[1].Id], LostRentalIds = [issue.Rentals[2].Id],
            Reason = "One damaged and one lost", SettlementConfirmed = true
        };
        var result = await fixture.Operations(context).ReturnRentalQuantityAsync(request, default);
        Assert.Equal((20000m, 40000m, 3, "Completed"), (result.RefundAmount, result.RetainedAmount, result.StockQuantity, result.OrderStatus));
        var lost = await context.Rentals.AsNoTracking().SingleAsync(rental => rental.Id == issue.Rentals[2].Id);
        Assert.Equal("Lost", lost.Status);
        Assert.Null(lost.ReturnTime);
        Assert.NotNull(lost.ResolvedAtUtc);
        var replay = await fixture.Operations(context).ReturnRentalQuantityAsync(request, default);
        Assert.Equal(result.RequestId, replay.RequestId);
        Assert.Equal(2, await context.RentalTransactions.CountAsync(item => item.OrderId == issue.OrderId));
        Assert.Equal(3, await context.Products.Where(product => product.Id == fixture.FirstId).Select(product => product.StockQuantity).SingleAsync());
    }

    [Fact]
    public async Task SingleDamagedReturnMapsToTheRentalState()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var db = fixture.Context();
        var issue = await fixture.Operations(db).CheckoutRentalAsync(fixture.Request(1), default);
        var response = await fixture.Operations(db).ReturnRentalAsync(new ReturnRentalCommand
        {
            RequestId = Guid.NewGuid(), RentalId = issue.Rentals[0].Id, OperatorId = fixture.ActorId,
            Condition = "Damaged", Reason = "Condition recorded", SettlementConfirmed = true
        }, default);

        Assert.Equal("Damaged", response.Rental.Status);
        Assert.NotNull(response.Rental.ReturnTime);
        Assert.Equal(4, response.StockQuantity);
    }

    private sealed class Fixture(DbContextOptions<SmartPoolDbContext> options, Guid actorId) : IAsyncDisposable
    {
        public Guid ActorId { get; } = actorId;
        public Guid FirstId { get; } = Guid.NewGuid();
        public Guid SecondId { get; } = Guid.NewGuid();
        private readonly List<Guid> customerIds = [];
        public async Task<Guid> AddCustomerAsync(SmartPoolDbContext db, string name, string? phone)
        {
            var user = new User { Id = Guid.NewGuid(), Username = $"r1-{Guid.NewGuid():N}", PasswordHash = "test-only",
                Email = $"{Guid.NewGuid():N}@example.test", Phone = phone, Status = "Active", IsDeleted = false,
                RoleId = await db.Roles.Where(x => x.Name == "CUSTOMER").Select(x => x.Id).FirstAsync() };
            db.Users.Add(user);
            db.UserProfiles.Add(new UserProfile { UserId = user.Id, FullName = name });
            await db.SaveChangesAsync();
            customerIds.Add(user.Id);
            return user.Id;
        }
        public SmartPoolDbContext Context() => new(options);
        public ServiceOperations Operations(SmartPoolDbContext db) => new(db,
            new MapperConfiguration(_ => { }, NullLoggerFactory.Instance).CreateMapper(), TimeProvider.System, Options.Create(new SePayOptions()));
        public CheckoutRentalCommand Request(int quantity = 2) => new()
        {
            RequestId = Guid.NewGuid(), CustomerName = "QA customer", CustomerPhone = "0901234567", OperatorId = ActorId,
            CollectionConfirmed = true, Items = [new() { ProductId = FirstId, Quantity = quantity, ExpectedUnitPrice = 10000 }]
        };
        public static async Task<Fixture> CreateAsync()
        {
            var options = await IntegrationTestDatabase.CreateOptionsAsync();
            await using var db = new SmartPoolDbContext(options);
            var fixture = new Fixture(options, await db.Users.Select(user => user.Id).FirstAsync());
            db.Products.AddRange(
                new Product { Id = fixture.FirstId, Name = $"QA flow {fixture.FirstId:N}", Price = 10000, StockQuantity = 5, IsActive = true, IsDeleted = false },
                new Product { Id = fixture.SecondId, Name = $"QA flow {fixture.SecondId:N}", Price = 15000, StockQuantity = 4, IsActive = true, IsDeleted = false });
            await db.SaveChangesAsync();
            return fixture;
        }
        public async ValueTask DisposeAsync()
        {
            await using var db = Context();
            var ids = new[] { FirstId, SecondId };
            var orders = await db.Rentals.Where(rental => ids.Contains(rental.ProductId)).Select(rental => rental.OrderId).Distinct().ToListAsync();
            await db.InventoryLogs.Where(log => ids.Contains(log.ProductId)).ExecuteDeleteAsync();
            await db.Rentals.Where(rental => ids.Contains(rental.ProductId)).ExecuteDeleteAsync();
            await db.RentalTransactions.Where(item => orders.Contains(item.OrderId)).ExecuteDeleteAsync();
            await db.Payments.Where(payment => orders.Contains(payment.OrderId)).ExecuteDeleteAsync();
            await db.OrderDetails.Where(detail => orders.Contains(detail.OrderId)).ExecuteDeleteAsync();
            await db.Orders.Where(order => orders.Contains(order.Id)).ExecuteDeleteAsync();
            await db.Products.Where(product => ids.Contains(product.Id)).ExecuteDeleteAsync();
            await db.UserProfiles.Where(x => customerIds.Contains(x.UserId)).ExecuteDeleteAsync();
            await db.Users.Where(x => customerIds.Contains(x.Id)).ExecuteDeleteAsync();
        }
    }
}
