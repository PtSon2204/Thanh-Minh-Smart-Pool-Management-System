using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SmartPool.API.Controllers;
using SmartPool.API.Extensions;
using SmartPool.Application;
using SmartPool.Application.Interfaces.Services;
using SmartPool.Domain.Entities;
using SmartPool.Infrastructure;
using SmartPool.Infrastructure.Persistence.DbContext;

namespace SmartPool.IntegrationTests.ManagePayments;

public sealed class PaymentManagementApiTests
{
    #region Counter Payment List & Detail (PM-LS-01 .. PM-LS-02)

    [Fact]
    [Trait("TestCaseId", "PM-LS-01")]
    public async Task AdminCanFilterCompletedCounterPaymentsByMethodAndCustomerName()
    {
        await using var fixture = await Fixture.CreateAsync();
        var (orderId, customerName) = await fixture.SellOfflineCounterTicketsAsync();
        var paymentId = await fixture.PaymentIdForOrderAsync(orderId);

        fixture.Use("ADMIN");
        var list = await fixture.Client.GetAsync(
            $"/api/payments?status=COMPLETED&paymentMethod=cash&search={Uri.EscapeDataString(customerName)}&pageIndex=1&pageSize=5");

        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        using var listBody = System.Text.Json.JsonDocument.Parse(await list.Content.ReadAsStringAsync());
        var root = listBody.RootElement;
        Assert.Equal(1, root.GetProperty("totalCount").GetInt32());
        Assert.Equal(1, root.GetProperty("pageIndex").GetInt32());
        Assert.Equal(5, root.GetProperty("pageSize").GetInt32());
        var summary = Assert.Single(root.GetProperty("items").EnumerateArray());
        Assert.Equal(paymentId, summary.GetProperty("paymentId").GetGuid());
        Assert.Equal(customerName, summary.GetProperty("customerName").GetString());
        Assert.Equal(60000m, summary.GetProperty("amount").GetDecimal());
        Assert.Equal("CASH", summary.GetProperty("paymentMethod").GetString());
        Assert.Equal("COMPLETED", summary.GetProperty("status").GetString());
        Assert.Contains("QA Payment Ticket", summary.GetProperty("itemsSummary").GetString());
    }

    [Fact]
    [Trait("TestCaseId", "PM-LS-02")]
    public async Task AdminCanReadCompletedCounterPaymentDetailWithOrderAndTicketLine()
    {
        await using var fixture = await Fixture.CreateAsync();
        var (orderId, customerName) = await fixture.SellOfflineCounterTicketsAsync();
        var paymentId = await fixture.PaymentIdForOrderAsync(orderId);

        fixture.Use("ADMIN");
        var detail = await fixture.Client.GetAsync($"/api/payments/{paymentId}");

        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        using var detailBody = System.Text.Json.JsonDocument.Parse(await detail.Content.ReadAsStringAsync());
        var payment = detailBody.RootElement;
        Assert.Equal(orderId, payment.GetProperty("orderId").GetGuid());
        Assert.Equal(customerName, payment.GetProperty("customerName").GetString());
        Assert.Equal("COMPLETED", payment.GetProperty("orderStatus").GetString());
        var item = Assert.Single(payment.GetProperty("items").EnumerateArray());
        Assert.Equal("QA Payment Ticket", item.GetProperty("itemName").GetString());
        Assert.Equal("VE_LUOT", item.GetProperty("ticketCategory").GetString());
        Assert.Equal(2, item.GetProperty("quantity").GetInt32());
        Assert.Equal(30000m, item.GetProperty("unitPrice").GetDecimal());
    }

    #endregion

    #region Online Payment Pending & Completed (PM-ON-01 .. PM-ON-02)

    [Fact]
    [Trait("TestCaseId", "PM-ON-01")]
    public async Task AdminCanSeePendingOnlinePaymentBeforeWebhook()
    {
        await using var fixture = await Fixture.CreateAsync();
        var (orderId, _) = await fixture.CheckoutOnlineTicketAsync();
        var paymentId = await fixture.PaymentIdForOrderAsync(orderId);

        fixture.Use("ADMIN");
        var pending = await fixture.Client.GetAsync(
            $"/api/payments?status=PENDING&search={Uri.EscapeDataString("QA Online Customer")}");

        Assert.Equal(HttpStatusCode.OK, pending.StatusCode);
        using var pendingBody = System.Text.Json.JsonDocument.Parse(await pending.Content.ReadAsStringAsync());
        Assert.Contains(pendingBody.RootElement.GetProperty("items").EnumerateArray(), item =>
            item.GetProperty("paymentId").GetGuid() == paymentId
            && item.GetProperty("status").GetString() == "PENDING");
    }

    [Fact]
    [Trait("TestCaseId", "PM-ON-02")]
    public async Task AdminCanReadCompletedOnlinePaymentDetailWithIssuedTicketAfterWebhook()
    {
        await using var fixture = await Fixture.CreateAsync();
        var (orderId, transactionRef) = await fixture.CheckoutOnlineTicketAsync();
        var paymentId = await fixture.PaymentIdForOrderAsync(orderId);

        fixture.Client.DefaultRequestHeaders.Authorization = null;
        var webhook = await fixture.Client.PostAsJsonAsync("/api/sepay/webhook", new
        {
            content = $"Payment {transactionRef}",
            transferAmount = 25000,
            referenceCode = fixture.Name("QA_BANK")
        });
        Assert.Equal(HttpStatusCode.OK, webhook.StatusCode);

        fixture.Use("ADMIN");
        var detail = await fixture.Client.GetAsync($"/api/payments/{paymentId}");

        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        using var detailBody = System.Text.Json.JsonDocument.Parse(await detail.Content.ReadAsStringAsync());
        var payment = detailBody.RootElement;
        Assert.Equal("COMPLETED", payment.GetProperty("status").GetString());
        Assert.Equal("COMPLETED", payment.GetProperty("orderStatus").GetString());
        Assert.Equal("QA Online Customer", payment.GetProperty("customerName").GetString());
        Assert.Equal(25000m, payment.GetProperty("amount").GetDecimal());
        var ticket = Assert.Single(payment.GetProperty("tickets").EnumerateArray());
        Assert.Equal("QA Payment Ticket", ticket.GetProperty("ticketName").GetString());
        Assert.Equal(2, ticket.GetProperty("remainingEntries").GetInt32());
    }

    #endregion

    #region Authorization & Not Found (PM-AU-01 .. PM-AU-04, PM-NF-01)

    [Fact]
    [Trait("TestCaseId", "PM-AU-01")]
    public async Task AnonymousRequestsToPaymentListReturnUnauthorized()
    {
        await using var fixture = await Fixture.CreateAsync();

        var response = await fixture.Client.GetAsync("/api/payments");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    [Trait("TestCaseId", "PM-AU-02")]
    public async Task AnonymousRequestsToPaymentDetailReturnUnauthorized()
    {
        await using var fixture = await Fixture.CreateAsync();

        var response = await fixture.Client.GetAsync($"/api/payments/{Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    [Trait("TestCaseId", "PM-AU-03")]
    public async Task SalesWithoutPermissionCannotReadPaymentList()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Use("SALES");

        var response = await fixture.Client.GetAsync("/api/payments");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    [Trait("TestCaseId", "PM-AU-04")]
    public async Task SalesWithoutPermissionCannotReadPaymentDetail()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Use("SALES");

        var response = await fixture.Client.GetAsync($"/api/payments/{Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    [Trait("TestCaseId", "PM-NF-01")]
    public async Task AdminGetsNotFoundForMissingPayment()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Use("ADMIN");

        var response = await fixture.Client.GetAsync($"/api/payments/{Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    #endregion

    #region Rental QR Payment & Webhook Routing (PM-RN-01 .. PM-RN-02)

    [Fact]
    [Trait("TestCaseId", "PM-RN-01")]
    public async Task AdminCanReadIssuedRentalPaymentInPaymentManagement()
    {
        await using var fixture = await Fixture.CreateAsync();
        var productId = await fixture.AddProductAsync();
        fixture.Use("ADMIN");

        var qr = await fixture.Client.PostAsJsonAsync("/api/rentals/payments/qr", new
        {
            requestId = Guid.NewGuid(),
            customerName = "QA Rental Customer",
            customerPhone = "0900000002",
            items = new[] { new { productId, quantity = 1, expectedUnitPrice = 10000 } }
        });
        Assert.Equal(HttpStatusCode.Created, qr.StatusCode);
        using var qrBody = System.Text.Json.JsonDocument.Parse(await qr.Content.ReadAsStringAsync());
        var intentId = qrBody.RootElement.GetProperty("id").GetGuid();
        var orderId = qrBody.RootElement.GetProperty("orderId").GetGuid();
        var transactionRef = qrBody.RootElement.GetProperty("transactionRef").GetString()!;
        var totalToCollect = qrBody.RootElement.GetProperty("totalToCollect").GetDecimal();
        fixture.TrackRentalIntent(intentId);
        fixture.TrackOrder(orderId);

        fixture.Client.DefaultRequestHeaders.Authorization = null;
        var webhook = await fixture.Client.PostAsJsonAsync("/api/sepay/rental/webhook", new
        {
            id = fixture.NextBankEventId(),
            transferType = "in",
            accountNumber = "test-account",
            transferAmount = totalToCollect,
            content = transactionRef,
            referenceCode = fixture.Name("QA_RENTAL_BANK")
        });
        Assert.Equal(HttpStatusCode.OK, webhook.StatusCode);

        fixture.Use("ADMIN");
        var status = await fixture.Client.GetAsync($"/api/rentals/payments/{intentId}");
        Assert.Equal(HttpStatusCode.OK, status.StatusCode);
        using var statusBody = System.Text.Json.JsonDocument.Parse(await status.Content.ReadAsStringAsync());
        Assert.Equal("ISSUED", statusBody.RootElement.GetProperty("status").GetString());
        Assert.Single(statusBody.RootElement.GetProperty("issuedResult").GetProperty("rentals").EnumerateArray());

        var paymentId = await fixture.PaymentIdForOrderAsync(orderId);
        var detail = await fixture.Client.GetAsync($"/api/payments/{paymentId}");
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        using var detailBody = System.Text.Json.JsonDocument.Parse(await detail.Content.ReadAsStringAsync());
        var payment = detailBody.RootElement;
        Assert.Equal("COMPLETED", payment.GetProperty("status").GetString());
        Assert.Equal("TRANSFER", payment.GetProperty("paymentMethod").GetString());
        Assert.Equal(10000m, payment.GetProperty("amount").GetDecimal());
        Assert.Equal("QA Rental Customer", payment.GetProperty("customerName").GetString());
        Assert.Equal("Renting", payment.GetProperty("orderStatus").GetString());
        var item = Assert.Single(payment.GetProperty("items").EnumerateArray());
        Assert.Equal("QA Rental Product", item.GetProperty("itemName").GetString());
        Assert.Equal(10000m, item.GetProperty("unitPrice").GetDecimal());
    }

    [Fact]
    [Trait("TestCaseId", "PM-RN-02")]
    public async Task WebhookRoutesIgnoreInvalidOrMismatchedRentalReferences()
    {
        await using var fixture = await Fixture.CreateAsync();

        var ignored = await fixture.Client.PostAsJsonAsync("/api/sepay/rental/webhook", new
        {
            id = fixture.NextBankEventId(),
            content = "rn12345",
            transferAmount = 30000
        });
        Assert.Equal(HttpStatusCode.OK, ignored.StatusCode);
        using var ignoredBody = System.Text.Json.JsonDocument.Parse(await ignored.Content.ReadAsStringAsync());
        Assert.True(ignoredBody.RootElement.GetProperty("success").GetBoolean());
        Assert.Equal("No valid rental TransactionRef found. Ignored.", ignoredBody.RootElement.GetProperty("message").GetString());

        var wrongRoute = await fixture.Client.PostAsJsonAsync("/api/sepay/webhook", new
        {
            id = fixture.NextBankEventId(),
            content = "RN999999",
            transferAmount = 30000
        });
        Assert.Equal(HttpStatusCode.OK, wrongRoute.StatusCode);
        using var wrongRouteBody = System.Text.Json.JsonDocument.Parse(await wrongRoute.Content.ReadAsStringAsync());
        Assert.True(wrongRouteBody.RootElement.GetProperty("success").GetBoolean());
        Assert.Equal("No valid TransactionRef found. Ignored.", wrongRouteBody.RootElement.GetProperty("message").GetString());
    }

    #endregion

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly DbContextOptions<SmartPoolDbContext> options;
        private readonly WebApplication app;
        private readonly Dictionary<string, User> users;
        private readonly HashSet<Guid> ticketTypeIds = [];
        private readonly HashSet<Guid> productIds = [];
        private readonly HashSet<Guid> ticketIds = [];
        private readonly HashSet<Guid> orderIds = [];
        private readonly HashSet<Guid> rentalIntentIds = [];
        private readonly HashSet<Guid> userIds;
        private readonly HashSet<Guid> roleIds;
        private static long nextBankEventId = DateTime.UtcNow.Ticks;

        private Fixture(DbContextOptions<SmartPoolDbContext> options, WebApplication app,
            Dictionary<string, User> users, HashSet<Guid> userIds, HashSet<Guid> roleIds)
        {
            this.options = options;
            this.app = app;
            this.users = users;
            this.userIds = userIds;
            this.roleIds = roleIds;
            Client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
            using var scope = app.Services.CreateScope();
            var tokens = scope.ServiceProvider.GetRequiredService<IAccessTokenService>();
            Tokens = users.ToDictionary(item => item.Key,
                item => tokens.CreateToken(item.Value, item.Value.Role!.Name).Token);
        }

        public HttpClient Client { get; }
        private Dictionary<string, string> Tokens { get; }

        public static async Task<Fixture> CreateAsync()
        {
            var options = await IntegrationTestDatabase.CreateOptionsAsync();
            await using var db = new SmartPoolDbContext(options);
            var suffix = Guid.NewGuid().ToString("N");
            var permissions = new Dictionary<string, string>
            {
                ["ADMIN"] = """{"payments":["read"],"ticket_types":["read","create","update","delete"],"ticket_sales":["read","create"],"rentals":["read","create","update"]}""",
                ["SALES"] = """{"ticket_sales":["read","create"]}""",
                ["CUSTOMER"] = """{"ticket_types":["read"],"customer_tickets":["read","create","update"]}"""
            };
            var roles = permissions.ToDictionary(item => item.Key, item => new Role
            {
                Id = Guid.NewGuid(),
                Name = $"QA_PAYMENT_{item.Key}_{suffix}",
                Permissions = item.Value,
                IsDeleted = false
            });
            db.Roles.AddRange(roles.Values);
            var users = roles.ToDictionary(item => item.Key, item => new User
            {
                Id = Guid.NewGuid(),
                Role = item.Value,
                Username = $"qa_payment_{item.Key}_{suffix}",
                Email = $"{item.Key.ToLowerInvariant()}_{suffix}@example.test",
                PasswordHash = "test-only",
                Phone = item.Key == "CUSTOMER" ? "0900000001" : null,
                Status = "ACTIVE",
                IsDeleted = false
            });
            db.Users.AddRange(users.Values);
            db.UserProfiles.Add(new UserProfile
            {
                UserId = users["CUSTOMER"].Id,
                FullName = "QA Online Customer",
                Address = "Test address"
            });
            await db.SaveChangesAsync();

            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = IntegrationTestDatabase.GetConnectionString(),
                ["ConnectionStrings:Redis"] = IntegrationTestSettings.RedisConnection,
                ["JwtSettings:SecretKey"] = "payment-management-integration-tests-signing-key",
                ["JwtSettings:Issuer"] = "payment-management-tests",
                ["JwtSettings:Audience"] = "payment-management-tests",
                ["JwtSettings:AccessTokenExpirationMinutes"] = "5",
                ["SePay:ApiKey"] = "test-only",
                ["SePay:AccountNumber"] = "test-account",
                ["SePay:BankId"] = "test-bank",
                ["SePay:AccountName"] = "Test",
                ["CloudinarySettings:ApiKey"] = "test",
                ["CloudinarySettings:ApiSecret"] = "test",
                ["CloudinarySettings:CloudName"] = "test"
            });
            builder.Services.AddApplicationServices(builder.Configuration);
            builder.Services.AddInfrastructureServices(builder.Configuration);
            builder.Services.AddApiAuthorization();
            builder.Services.AddControllers().AddApplicationPart(typeof(PaymentsController).Assembly);
            var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapControllers();
            try
            {
                await app.StartAsync();
                return new Fixture(options, app, users, users.Values.Select(user => user.Id).ToHashSet(),
                    roles.Values.Select(role => role.Id).ToHashSet());
            }
            catch
            {
                await app.DisposeAsync();
                await using var cleanup = new SmartPoolDbContext(options);
                cleanup.UserProfiles.RemoveRange(await cleanup.UserProfiles
                    .Where(profile => users.Values.Select(item => item.Id).Contains(profile.UserId)).ToListAsync());
                cleanup.Users.RemoveRange(await cleanup.Users
                    .Where(user => users.Values.Select(item => item.Id).Contains(user.Id)).ToListAsync());
                cleanup.Roles.RemoveRange(await cleanup.Roles
                    .Where(role => roles.Values.Select(item => item.Id).Contains(role.Id)).ToListAsync());
                await cleanup.SaveChangesAsync();
                throw;
            }
        }

        public void Use(string key) => Client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", Tokens[key]);

        public string Name(string prefix) => $"{prefix}_{Guid.NewGuid():N}";
        public void TrackOrder(Guid id) => orderIds.Add(id);
        public void TrackTicket(Guid id) => ticketIds.Add(id);
        public void TrackRentalIntent(Guid id) => rentalIntentIds.Add(id);
        public long NextBankEventId() => Interlocked.Increment(ref nextBankEventId);

        public async Task<(Guid OrderId, string CustomerName)> SellOfflineCounterTicketsAsync()
        {
            var ticketTypeId = await AddTicketTypeAsync();
            Use("SALES");
            var customerName = Name("QA Counter");

            var sale = await Client.PostAsJsonAsync("/api/tickets/sell-offline", new
            {
                items = new[] { new { ticketTypeId, quantity = 2, requestedEntries = 3 } },
                customerName,
                customerPhone = "0900000000"
            });
            Assert.Equal(HttpStatusCode.OK, sale.StatusCode);
            using var saleBody = System.Text.Json.JsonDocument.Parse(await sale.Content.ReadAsStringAsync());
            var orderId = saleBody.RootElement.GetProperty("orderId").GetGuid();
            TrackOrder(orderId);
            foreach (var ticket in saleBody.RootElement.GetProperty("tickets").EnumerateArray())
                TrackTicket(ticket.GetProperty("id").GetGuid());
            return (orderId, customerName);
        }

        public async Task<(Guid OrderId, string TransactionRef)> CheckoutOnlineTicketAsync()
        {
            var ticketTypeId = await AddTicketTypeAsync(price: 12500);
            Use("CUSTOMER");

            var checkout = await Client.PostAsJsonAsync("/api/tickets/checkout", new
            {
                items = new[] { new { ticketTypeId, quantity = 1, requestedEntries = 2 } }
            });
            Assert.Equal(HttpStatusCode.OK, checkout.StatusCode);
            using var checkoutBody = System.Text.Json.JsonDocument.Parse(await checkout.Content.ReadAsStringAsync());
            var orderId = checkoutBody.RootElement.GetProperty("orderId").GetGuid();
            TrackOrder(orderId);
            var transactionRef = checkoutBody.RootElement.GetProperty("transactionRef").GetString()!;
            Assert.Equal("PENDING", checkoutBody.RootElement.GetProperty("status").GetString());
            return (orderId, transactionRef);
        }

        public async Task<Guid> AddProductAsync()
        {
            var id = Guid.NewGuid();
            productIds.Add(id);
            await using var db = new SmartPoolDbContext(options);
            db.Products.Add(new Product
            {
                Id = id,
                Name = "QA Rental Product",
                Price = 10000,
                StockQuantity = 5,
                IsActive = true,
                IsDeleted = false
            });
            await db.SaveChangesAsync();
            return id;
        }

        public async Task<Guid> AddTicketTypeAsync(decimal price = 10000)
        {
            var id = Guid.NewGuid();
            ticketTypeIds.Add(id);
            await using var db = new SmartPoolDbContext(options);
            db.TicketTypes.Add(new TicketType
            {
                Id = id,
                Name = "QA Payment Ticket",
                TicketCategory = "VE_LUOT",
                Price = price,
                TotalEntries = 1,
                IsActive = true,
                IsDeleted = false
            });
            await db.SaveChangesAsync();
            return id;
        }

        public async Task<Guid> PaymentIdForOrderAsync(Guid orderId)
        {
            await using var db = new SmartPoolDbContext(options);
            return await db.Payments.Where(payment => payment.OrderId == orderId)
                .Select(payment => payment.Id).SingleAsync();
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await app.StopAsync();
            await app.DisposeAsync();
            await using var db = new SmartPoolDbContext(options);
            var allOrderIds = orderIds.Concat(await db.Orders
                .Where(order => order.UserId != null && userIds.Contains(order.UserId.Value))
                .Select(order => order.Id).ToListAsync()).Distinct().ToArray();
            await db.BankTransferReceipts.Where(receipt => receipt.OrderId.HasValue
                && allOrderIds.Contains(receipt.OrderId.Value)).ExecuteDeleteAsync();
            await db.RentalPaymentIntents.Where(intent => rentalIntentIds.Contains(intent.Id)).ExecuteDeleteAsync();
            await db.EntryLogs.Where(log => log.TicketId != null && ticketIds.Contains(log.TicketId.Value))
                .ExecuteDeleteAsync();
            await db.RentalTransactions.Where(item => allOrderIds.Contains(item.OrderId)).ExecuteDeleteAsync();
            await db.InventoryLogs.Where(item => productIds.Contains(item.ProductId)).ExecuteDeleteAsync();
            await db.Rentals.Where(item => productIds.Contains(item.ProductId)).ExecuteDeleteAsync();
            await db.Tickets.Where(ticket => ticketIds.Contains(ticket.Id)
                || userIds.Contains(ticket.UserId ?? Guid.Empty)).ExecuteDeleteAsync();
            await db.Payments.Where(payment => allOrderIds.Contains(payment.OrderId)).ExecuteDeleteAsync();
            await db.OrderDetails.Where(detail => allOrderIds.Contains(detail.OrderId)).ExecuteDeleteAsync();
            await db.Orders.Where(order => allOrderIds.Contains(order.Id)).ExecuteDeleteAsync();
            await db.TicketTypes.Where(type => ticketTypeIds.Contains(type.Id)).ExecuteDeleteAsync();
            await db.Products.Where(product => productIds.Contains(product.Id)).ExecuteDeleteAsync();
            await db.UserProfiles.Where(profile => userIds.Contains(profile.UserId)).ExecuteDeleteAsync();
            await db.Users.Where(user => userIds.Contains(user.Id)).ExecuteDeleteAsync();
            await db.Roles.Where(role => roleIds.Contains(role.Id)).ExecuteDeleteAsync();
        }
    }
}
