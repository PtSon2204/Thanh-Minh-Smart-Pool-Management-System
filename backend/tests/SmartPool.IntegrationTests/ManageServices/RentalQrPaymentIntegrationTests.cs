using AutoMapper;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SmartPool.Application.Features.ManageServices.Commands.CheckoutRental;
using SmartPool.Application.Features.ManageServices.Commands.ReturnRentalQuantity;
using SmartPool.Application.Features.ManageServices.Payments;
using SmartPool.Application.Features.ManageServices;
using SmartPool.Domain.Entities;
using SmartPool.Infrastructure.Persistence.DbContext;
using SmartPool.Infrastructure.Persistence.Repositories.Services;

namespace SmartPool.IntegrationTests.ManageServices;

public sealed class RentalQrPaymentIntegrationTests
{
    [Fact]
    public async Task R1_registered_QR_keeps_profile_snapshot_and_owner_through_replay_and_fake_transfer()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var db = fixture.Context();
        var customer = await fixture.AddCustomerAsync(db);
        var command = fixture.QrRequest(2);
        command.CustomerType = "REGISTERED";
        command.CustomerUserId = customer;
        var operations = fixture.Operations(db);
        var intent = await operations.CreateQrAsync(command, default);
        Assert.Equal("QR profile", intent.CustomerName);
        Assert.NotEqual(command.CustomerPhone, intent.CustomerPhone);
        var profile = await db.UserProfiles.SingleAsync(x => x.UserId == customer);
        profile.FullName = "Profile changed after QR";
        var user = await db.Users.SingleAsync(x => x.Id == customer);
        user.Phone = $"09{Random.Shared.Next(10000000, 99999999)}";
        await db.SaveChangesAsync();
        var replay = await operations.CreateQrAsync(command, default);
        Assert.Equal(intent.Id, replay.Id);
        Assert.Equal(intent.CustomerName, replay.CustomerName);
        command.CustomerUserId = Guid.NewGuid();
        await Assert.ThrowsAsync<ServiceConflictException>(() => operations.CreateQrAsync(command, default));
        command.CustomerUserId = customer;
        await operations.ApplyTransferAsync(fixture.Transfer(intent.TransactionRef, intent.TotalToCollect), default);
        var issued = await operations.CreateQrAsync(command, default);
        Assert.Equal(RentalPaymentPolicy.Issued, issued.Status);
        Assert.Equal(customer, (await db.Orders.AsNoTracking().SingleAsync(x => x.Id == intent.OrderId)).UserId);
        Assert.Equal(2, await db.Rentals.CountAsync(x => x.OrderId == intent.OrderId));
        Assert.Equal(3, await fixture.ReadStockAsync());
        Assert.Single(await db.Payments.Where(x => x.OrderId == intent.OrderId).ToListAsync());
    }

    [Fact]
    public async Task R1_legacy_pending_QR_replays_and_issues_without_rehashing_or_relinking()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var db = fixture.Context();
        var command = fixture.QrRequest(1);
        var operations = fixture.Operations(db);
        var intent = await operations.CreateQrAsync(command, default);
        var legacyHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            System.Text.Json.JsonSerializer.Serialize(new { Method = "TRANSFER", command.OperatorId,
                CustomerName = command.CustomerName!.Trim(), CustomerPhone = command.CustomerPhone!.Trim(),
                Items = command.Items.OrderBy(x => x.ProductId).Select(x => new { x.ProductId, x.Quantity, x.ExpectedUnitPrice }).ToArray() }))));
        var stored = await db.RentalPaymentIntents.AsNoTracking().SingleAsync(x => x.Id == intent.Id);
        var lines = System.Text.Json.Nodes.JsonNode.Parse(stored.LinesJson)!.AsArray();
        foreach (var line in lines) line!.AsObject().Remove("CustomerInputHash");
        var legacyLines = lines.ToJsonString();
        await db.RentalPaymentIntents.Where(x => x.Id == intent.Id).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.RequestHash, legacyHash).SetProperty(x => x.LinesJson, legacyLines));
        Assert.Equal(intent.Id, (await operations.CreateQrAsync(command, default)).Id);
        command.CustomerType = "REGISTERED";
        command.CustomerUserId = Guid.NewGuid();
        await Assert.ThrowsAsync<ServiceConflictException>(() => operations.CreateQrAsync(command, default));
        command.CustomerType = null;
        command.CustomerUserId = null;
        await operations.ApplyTransferAsync(fixture.Transfer(intent.TransactionRef, intent.TotalToCollect), default);
        Assert.Equal(RentalPaymentPolicy.Issued, (await operations.CreateQrAsync(command, default)).Status);
        Assert.Null((await db.Orders.AsNoTracking().SingleAsync(x => x.Id == intent.OrderId)).UserId);
        Assert.Equal(legacyHash, await db.RentalPaymentIntents.Where(x => x.Id == intent.Id).Select(x => x.RequestHash).SingleAsync());
        Assert.Equal(4, await fixture.ReadStockAsync());
    }

    [Fact]
    public async Task GivenDuplicateRentalEvent_WhenApplyingConcurrently_ThenItCreditsOneReceiptAndFlagsChangedPayload()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var db = fixture.Context();
        var rentalOperations = fixture.Operations(db);
        var intent = await rentalOperations.CreateQrAsync(fixture.QrRequest(1), default);
        var legacyReference = $"RN{intent.Id:N}".ToUpperInvariant();
        var storedIntent = await db.RentalPaymentIntents.SingleAsync(item => item.Id == intent.Id);
        storedIntent.Reference = legacyReference;
        await db.SaveChangesAsync();
        var transfer = fixture.Transfer(legacyReference, 30000);
        await using var firstEventDb = fixture.Context();
        await using var secondEventDb = fixture.Context();
        var firstOperations = fixture.Operations(firstEventDb);
        var secondOperations = fixture.Operations(secondEventDb);

        var concurrentResults = await Task.WhenAll(firstOperations.ApplyTransferAsync(transfer, default), secondOperations.ApplyTransferAsync(transfer, default));
        var replay = await firstOperations.ApplyTransferAsync(transfer, default);
        var collision = await secondOperations.ApplyTransferAsync(transfer with { Amount = 31000 }, default);

        Assert.All(concurrentResults, result => Assert.True(result.Success));
        Assert.True(replay.Success);
        Assert.True(collision.Success);
        var status = await rentalOperations.GetPaymentAsync(intent.Id, default);
        Assert.Equal(RentalPaymentPolicy.Issued, status.Status);
        Assert.Equal(30000m, status.PaidAmount);
        Assert.True(status.RequiresReconciliation);
        Assert.Equal(1, await db.BankTransferReceipts.CountAsync(item => item.OrderId == intent.OrderId && item.Disposition == "RENTAL_APPLIED"));
        Assert.Equal(1, await db.Rentals.CountAsync(item => item.OrderId == intent.OrderId));
    }

    [Fact]
    public async Task GivenConcurrentRequestsWithTheSameShortPrefix_WhenCreatingQr_ThenReferencesRemainUnique()
    {
        await using var fixture = await Fixture.CreateAsync();
        var first = fixture.QrRequest(1);
        var second = fixture.QrRequest(1);
        first.RequestId = Guid.Parse("7a3f2c00-0000-4000-8000-000000000001");
        second.RequestId = Guid.Parse("7a3f2c00-0000-4000-8000-000000000002");
        await using var firstDb = fixture.Context();
        await using var secondDb = fixture.Context();

        var results = await Task.WhenAll(
            fixture.Operations(firstDb).CreateQrAsync(first, default),
            fixture.Operations(secondDb).CreateQrAsync(second, default));
        var replay = await fixture.Operations(firstDb).CreateQrAsync(first, default);

        Assert.All(results, result => Assert.Matches("^RN[0-9A-F]{6}$", result.TransactionRef));
        Assert.NotEqual(results[0].TransactionRef, results[1].TransactionRef);
        Assert.Equal(results[0].TransactionRef, replay.TransactionRef);
        Assert.Equal(3, await fixture.ReadStockAsync());
    }

    [Fact]
    public async Task GivenVerifiedOverpayment_WhenIssuingAndReturningNormally_ThenFeeStaysRevenueAndRefundIsRecordedAsCash()
    {
        await using var fixture = await Fixture.CreateAsync();
        var request = fixture.QrRequest(2);
        RentalPaymentStatusResponse intent;
        await using (var db = fixture.Context())
        {
            intent = await fixture.Operations(db).CreateQrAsync(request, default);
            Assert.Equal(RentalPaymentPolicy.Pending, intent.Status);
            Assert.Equal((20000m, 40000m, 60000m), (intent.FeeAmount, intent.DepositAmount, intent.TotalToCollect));
        }
        Assert.Equal(3, await fixture.ReadStockAsync());
        await using (var db = fixture.Context())
        {
            Assert.False(await db.Rentals.AnyAsync(item => item.OrderId == intent.OrderId));
            Assert.False(await db.Payments.AnyAsync(item => item.OrderId == intent.OrderId));
            Assert.False(await db.RentalTransactions.AnyAsync(item => item.OrderId == intent.OrderId));
        }

        await using (var db = fixture.Context())
        {
            var result = await fixture.Operations(db).ApplyTransferAsync(
                fixture.Transfer(intent.TransactionRef, 10000), default);
            Assert.True(result.Success);
            var partial = await fixture.Operations(db).GetPaymentAsync(intent.Id, default);
            Assert.Equal(RentalPaymentPolicy.Partial, partial.Status);
            Assert.Equal(50000m, partial.RemainingAmount);
            Assert.False(await db.Rentals.AnyAsync(item => item.OrderId == intent.OrderId));
        }
        await using (var db = fixture.Context())
        {
            var result = await fixture.Operations(db).ApplyTransferAsync(
                fixture.Transfer(intent.TransactionRef, 55000), default);
            Assert.True(result.Success);
        }
        await using var issueDb = fixture.Context();
        await using var concurrentIssueDb = fixture.Context();
        var operations = fixture.Operations(issueDb);
        var concurrentIssueOperations = fixture.Operations(concurrentIssueDb);
        var paid = await operations.GetPaymentAsync(intent.Id, default);
        Assert.Equal(RentalPaymentPolicy.Issued, paid.Status);
        Assert.Equal((65000m, 0m, 5000m, true),
            (paid.PaidAmount, paid.RemainingAmount, paid.ExcessAmount, paid.RequiresReconciliation));

        var issueResults = await Task.WhenAll(
            operations.IssuePaymentAsync(intent.Id, fixture.OperatorId, default),
            concurrentIssueOperations.IssuePaymentAsync(intent.Id, fixture.OperatorId, default));
        var issued = issueResults[0];
        var replay = issueResults[1];
        Assert.Equal(issued.Rentals.Select(item => item.Id), replay.Rentals.Select(item => item.Id));
        Assert.Equal(3, await fixture.ReadStockAsync());
        Assert.Equal(2, await issueDb.Rentals.CountAsync(item => item.OrderId == intent.OrderId));
        var payment = await issueDb.Payments.Where(item => item.OrderId == intent.OrderId)
            .Select(item => new { item.Amount, item.PaymentMethod }).SingleAsync();
        Assert.Equal(20000m, payment.Amount);
        Assert.Equal("TRANSFER", payment.PaymentMethod);
        Assert.Equal((20000m, 40000m), await issueDb.RentalTransactions.Where(item => item.OrderId == intent.OrderId && item.Kind == "Collection")
            .Select(item => new ValueTuple<decimal, decimal>(item.FeeAmount, item.DepositAmount)).SingleAsync());
        var returnRequest = new ReturnRentalQuantityCommand
        {
            RequestId = Guid.NewGuid(), OrderId = intent.OrderId, ProductId = fixture.ProductId,
            OperatorId = fixture.OperatorId, RentalIds = issued.Rentals.Select(item => item.Id).ToList(),
            SettlementConfirmed = true
        };
        var returned = await operations.ReturnRentalQuantityAsync(returnRequest, default);
        var replayedReturn = await operations.ReturnRentalQuantityAsync(returnRequest, default);
        Assert.Equal(returned.RefundAmount, replayedReturn.RefundAmount);
        Assert.Equal((40000m, 0m), (returned.RefundAmount, returned.RetainedAmount));
        var transactions = await issueDb.RentalTransactions.Where(item => item.OrderId == intent.OrderId).ToListAsync();
        var settlement = Assert.Single(transactions, item => item.Kind == "Settlement");
        Assert.Equal("CASH", settlement.RefundMethod);
        Assert.Equal(fixture.OperatorId, settlement.ConfirmedByUserId);
        Assert.Equal(5, await fixture.ReadStockAsync());
        Assert.Equal(1, await issueDb.Payments.CountAsync(item => item.OrderId == intent.OrderId));
    }

    [Fact]
    public async Task GivenPartialReceiptAtDeadline_WhenExpiredThenPaidLate_ThenStockStaysReleasedAndMoneyNeedsReconciliation()
    {
        await using var fixture = await Fixture.CreateAsync();
        RentalPaymentStatusResponse intent;
        await using (var db = fixture.Context())
            intent = await fixture.Operations(db).CreateQrAsync(fixture.QrRequest(1), default);
        Assert.Equal(4, await fixture.ReadStockAsync());

        await using (var db = fixture.Context())
            Assert.True((await fixture.Operations(db).ApplyTransferAsync(fixture.Transfer(intent.TransactionRef, 10000), default)).Success);
        fixture.Clock.Advance(RentalPaymentPolicy.Lifetime);
        await using (var db = fixture.Context())
        {
            var expired = await fixture.Operations(db).GetPaymentAsync(intent.Id, default);
            Assert.Equal(RentalPaymentPolicy.Expired, expired.Status);
            Assert.Equal(5, await fixture.ReadStockAsync());
        }

        await using (var db = fixture.Context())
        {
            var late = await fixture.Operations(db).ApplyTransferAsync(fixture.Transfer(intent.TransactionRef, 50000), default);
            Assert.True(late.Success);
        }
        await using var finalDb = fixture.Context();
        var result = await fixture.Operations(finalDb).GetPaymentAsync(intent.Id, default);
        Assert.Equal(RentalPaymentPolicy.Expired, result.Status);
        Assert.Equal(60000m, result.PaidAmount);
        Assert.Equal(30000m, result.ExcessAmount);
        Assert.True(result.RequiresReconciliation);
        Assert.False(await finalDb.Rentals.AnyAsync(item => item.OrderId == intent.OrderId));
        Assert.False(await finalDb.RentalTransactions.AnyAsync(item => item.OrderId == intent.OrderId && item.Kind == "Collection"));
        Assert.Equal(2, await finalDb.BankTransferReceipts.CountAsync(item => item.OrderId == intent.OrderId));
        Assert.Equal(5, await fixture.ReadStockAsync());
    }

    private sealed class ManualClock(DateTimeOffset initial) : TimeProvider
    {
        public DateTimeOffset Now { get; private set; } = initial;
        public override DateTimeOffset GetUtcNow() => Now;
        public void Advance(TimeSpan duration) => Now = Now.Add(duration);
    }

    private sealed class Fixture(DbContextOptions<SmartPoolDbContext> options, Guid operatorId, ManualClock clock) : IAsyncDisposable
    {
        private static long nextEventId = DateTime.UtcNow.Ticks;
        private readonly DbContextOptions<SmartPoolDbContext> _options = options;
        public Guid OperatorId { get; } = operatorId;
        public Guid ProductId { get; } = Guid.NewGuid();
        public ManualClock Clock { get; } = clock;
        private readonly List<Guid> customerIds = [];
        public async Task<Guid> AddCustomerAsync(SmartPoolDbContext db)
        {
            var user = new User { Id = Guid.NewGuid(), Username = $"r1-qr-{Guid.NewGuid():N}", PasswordHash = "test-only",
                Email = $"{Guid.NewGuid():N}@example.test", Phone = $"09{Random.Shared.Next(10000000, 99999999)}",
                Status = "Active", IsDeleted = false,
                RoleId = await db.Roles.Where(x => x.Name == "CUSTOMER").Select(x => x.Id).FirstAsync() };
            db.Users.Add(user);
            db.UserProfiles.Add(new UserProfile { UserId = user.Id, FullName = "QR profile" });
            await db.SaveChangesAsync();
            customerIds.Add(user.Id);
            return user.Id;
        }

        public SmartPoolDbContext Context() => new(_options);

        public ServiceOperations Operations(SmartPoolDbContext context) => new(context,
            new MapperConfiguration(_ => { }, NullLoggerFactory.Instance).CreateMapper(), Clock,
            Options.Create(new SePayOptions()));

        public CreateRentalQrCommand QrRequest(int quantity) => new()
        {
            RequestId = Guid.NewGuid(), OperatorId = OperatorId, CustomerName = "QA QR customer", CustomerPhone = "0900000000",
            Items = [new() { ProductId = ProductId, Quantity = quantity, ExpectedUnitPrice = 10000 }]
        };

        public BankTransferEvent Transfer(string reference, decimal amount) => new(
            Interlocked.Increment(ref nextEventId), "test-account", amount, reference, $"BANK-{Guid.NewGuid():N}");

        public async Task<int> ReadStockAsync()
        {
            await using var context = Context();
            return await context.Products.Where(item => item.Id == ProductId).Select(item => item.StockQuantity!.Value).SingleAsync();
        }

        public static async Task<Fixture> CreateAsync()
        {
            var options = await IntegrationTestDatabase.CreateOptionsAsync();
            await using var context = new SmartPoolDbContext(options);
            var actor = await context.Users.Select(item => item.Id).FirstAsync();
            var now = new DateTimeOffset(2026, 10, 28, 10, 0, 0, TimeSpan.Zero);
            var fixture = new Fixture(options, actor, new ManualClock(now));
            context.Products.Add(new Product
            {
                Id = fixture.ProductId, Name = $"QA QR rental {fixture.ProductId:N}", Price = 10000,
                StockQuantity = 5, IsActive = true, IsDeleted = false, CreatedAt = now.UtcDateTime, UpdatedAt = now.UtcDateTime
            });
            await context.SaveChangesAsync();
            return fixture;
        }

        public async ValueTask DisposeAsync()
        {
            await using var context = Context();
            var orderIds = await context.OrderDetails.Where(item => item.ItemId == ProductId && item.ItemType == "Product")
                .Select(item => item.OrderId).Distinct().ToListAsync();
            orderIds.AddRange(await context.RentalPaymentIntents.Where(item => item.LinesJson.Contains(ProductId.ToString("D")))
                .Select(item => item.OrderId).ToListAsync());
            orderIds = orderIds.Distinct().ToList();
            await context.BankTransferReceipts.Where(item => item.OrderId.HasValue && orderIds.Contains(item.OrderId.Value)).ExecuteDeleteAsync();
            await context.RentalPaymentIntents.Where(item => orderIds.Contains(item.OrderId)).ExecuteDeleteAsync();
            await context.InventoryLogs.Where(item => item.ProductId == ProductId).ExecuteDeleteAsync();
            await context.Rentals.Where(item => item.ProductId == ProductId).ExecuteDeleteAsync();
            await context.RentalTransactions.Where(item => orderIds.Contains(item.OrderId)).ExecuteDeleteAsync();
            await context.Payments.Where(item => orderIds.Contains(item.OrderId)).ExecuteDeleteAsync();
            await context.OrderDetails.Where(item => orderIds.Contains(item.OrderId)).ExecuteDeleteAsync();
            await context.Orders.Where(item => orderIds.Contains(item.Id)).ExecuteDeleteAsync();
            await context.Products.Where(item => item.Id == ProductId).ExecuteDeleteAsync();
            await context.UserProfiles.Where(x => customerIds.Contains(x.UserId)).ExecuteDeleteAsync();
            await context.Users.Where(x => customerIds.Contains(x.Id)).ExecuteDeleteAsync();
        }
    }
}
