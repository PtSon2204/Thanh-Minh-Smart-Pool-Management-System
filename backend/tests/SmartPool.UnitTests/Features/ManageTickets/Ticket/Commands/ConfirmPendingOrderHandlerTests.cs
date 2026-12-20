using System.Linq.Expressions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using SmartPool.Application.Features.ManageTickets.Ticket.Commands.ConfirmPendingOrder;
using SmartPool.Application.Interfaces.Repositories;
using SmartPool.Application.Interfaces.Services;
using SmartPool.Application.Features.Notifications.Models;
using SmartPool.Domain.Entities;
using SmartPool.Domain.Enums;
using TicketTypeEntity = SmartPool.Domain.Entities.TicketType;
using PaymentEntity = SmartPool.Domain.Entities.Payment;
using OrderEntity = SmartPool.Domain.Entities.Order;
using OrderDetailEntity = SmartPool.Domain.Entities.OrderDetail;
using TicketEntity = SmartPool.Domain.Entities.Ticket;

namespace SmartPool.UnitTests.Features.ManageTickets.Ticket.Commands;

public sealed class ConfirmPendingOrderHandlerTests
{
    private static readonly DateTime Now = new(2026, 10, 25, 5, 0, 0, DateTimeKind.Utc);

    [Fact(DisplayName = "UTCID01 (A) - TransactionRef không tồn tại -> Trả thất bại và không khóa đơn")]
    public async Task UTCID01_TransactionReferenceMissing_ReturnsFailureWithoutLock()
    {
        var h = new Harness();
        var result = await h.Handle(new() { TransactionRef = "SP123456", ActualAmount = 100 });

        Assert.False(result.Success);
        Assert.Equal("TransactionRef not found.", result.Message);
        h.Operations.Verify(o => o.ExecuteLockedAsync(It.IsAny<Guid>(), It.IsAny<Func<OrderEntity?, CancellationToken, Task<ConfirmPendingOrderResponse>>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName = "UTCID02 (A) - Order không tồn tại khi khóa -> Trả thất bại")]
    public async Task UTCID02_OrderMissing_ReturnsFailure()
    {
        var h = new Harness(missingOrder: true);
        h.Payments.Add(h.PendingPayment);

        var result = await h.Handle(h.Command(amount: 100));

        Assert.False(result.Success);
        Assert.Equal("Order not found.", result.Message);
        h.TicketOrderOperations.Verify(o => o.ConfirmOrderAndAddTicketsAsync(It.IsAny<OrderEntity>(), It.IsAny<PaymentEntity>(), It.IsAny<PaymentEntity>(), It.IsAny<IEnumerable<TicketEntity>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName = "UTCID03 (A) - Không đọc lại được payment trong lock -> Trả TransactionRef not found")]
    public async Task UTCID03_PaymentMissingAfterLock_ReturnsFailure()
    {
        var h = new Harness();
        h.Payments.Add(h.PendingPayment);
        h.TicketOrderOperations.Setup(o => o.GetPaymentByOrderAndRefAsync(h.Order.Id, h.PendingPayment.TransactionRef!, It.IsAny<CancellationToken>()))
            .ReturnsAsync((PaymentEntity?)null);

        var result = await h.Handle(h.Command(amount: 100));

        Assert.False(result.Success);
        Assert.Equal("TransactionRef not found.", result.Message);
        h.TicketOrderOperations.Verify(o => o.ConfirmOrderAndAddTicketsAsync(It.IsAny<OrderEntity>(), It.IsAny<PaymentEntity>(), It.IsAny<PaymentEntity>(), It.IsAny<IEnumerable<TicketEntity>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName = "UTCID04 (A) - ActualAmount âm -> Trả lỗi số tiền và không lưu")]
    public async Task UTCID04_NegativeIncomingAmount_IsRejected()
    {
        var h = new Harness(); h.Payments.Add(h.PendingPayment);

        var result = await h.Handle(h.Command(amount: -1));

        Assert.False(result.Success);
        Assert.Equal("Invalid incoming amount.", result.Message);
        h.TicketOrderOperations.Verify(o => o.UpdateOrderWithPaymentAsync(It.IsAny<OrderEntity>(), It.IsAny<PaymentEntity>(), It.IsAny<CancellationToken>()), Times.Never);
        h.TicketOrderOperations.Verify(o => o.ConfirmOrderAndAddTicketsAsync(It.IsAny<OrderEntity>(), It.IsAny<PaymentEntity>(), It.IsAny<PaymentEntity>(), It.IsAny<IEnumerable<TicketEntity>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName = "UTCID05 (B) - ActualAmount bằng 0 khi FinalAmount lớn hơn 0 -> Trả lỗi số tiền")]
    public async Task UTCID05_ZeroIncomingAmountForPositiveDue_IsRejected()
    {
        var h = new Harness(); h.Payments.Add(h.PendingPayment);

        var result = await h.Handle(h.Command(amount: 0));

        Assert.False(result.Success);
        Assert.Equal("Invalid incoming amount.", result.Message);
        h.TicketOrderOperations.Verify(o => o.UpdateOrderWithPaymentAsync(It.IsAny<OrderEntity>(), It.IsAny<PaymentEntity>(), It.IsAny<CancellationToken>()), Times.Never);
        h.TicketOrderOperations.Verify(o => o.ConfirmOrderAndAddTicketsAsync(It.IsAny<OrderEntity>(), It.IsAny<PaymentEntity>(), It.IsAny<PaymentEntity>(), It.IsAny<IEnumerable<TicketEntity>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName = "UTCID06 (N) - BankReferenceCode đã xử lý -> Trả idempotent, không ghi nhận lặp")]
    public async Task UTCID06_DuplicateBankReference_ReturnsIdempotently()
    {
        var h = new Harness();
        h.Payments.AddRange([h.PendingPayment, new PaymentEntity { Id = Guid.NewGuid(), OrderId = h.Order.Id, TransactionRef = "BANK-1", Amount = 100, Status = "COMPLETED" }]);

        var result = await h.Handle(h.Command(amount: 100, bankReference: "BANK-1"));

        Assert.True(result.Success);
        Assert.Equal("Already processed (idempotent).", result.Message);
        Assert.Equal(h.Order.Id, result.OrderId);
        h.TicketOrderOperations.Verify(o => o.UpdateOrderWithPaymentAsync(It.IsAny<OrderEntity>(), It.IsAny<PaymentEntity>(), It.IsAny<CancellationToken>()), Times.Never);
        h.TicketOrderOperations.Verify(o => o.ConfirmOrderAndAddTicketsAsync(It.IsAny<OrderEntity>(), It.IsAny<PaymentEntity>(), It.IsAny<PaymentEntity>(), It.IsAny<IEnumerable<TicketEntity>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName = "UTCID07 (N) - Nhận thiếu tiền -> Ghi nhận payment đối soát, giữ đơn PENDING và không phát hành vé")]
    public async Task UTCID07_Underpayment_RecordsPaymentWithoutCompletingOrderOrIssuingTickets()
    {
        var userId = Guid.NewGuid();
        var ticketType = new TicketTypeEntity { Id = Guid.NewGuid(), TicketCategory = nameof(TicketCategoryEnum.VE_LUOT) };
        var detail = new OrderDetailEntity { Id = Guid.NewGuid(), OrderId = Guid.NewGuid(), ItemId = ticketType.Id, Quantity = 1 };
        var h = new Harness(userId: userId, details: [detail], ticketTypes: [ticketType]);
        detail.OrderId = h.Order.Id;
        h.Payments.Add(h.PendingPayment);

        var result = await h.Handle(h.Command(amount: 40, bankReference: "BANK-UNDER"));

        Assert.False(result.Success);
        Assert.Equal("PENDING", h.Order.Status);
        Assert.Equal("Underpayment. Expected: 100, Total received so far: 40, Remaining: 60", result.Message);
        Assert.Equal("PENDING", h.PendingPayment.Status);
        var receipt = Assert.Single(h.AddedPayments);
        Assert.Equal(40, receipt.Amount);
        Assert.Equal("BANK-UNDER", receipt.TransactionRef);
        Assert.Equal("COMPLETED", receipt.Status);
        Assert.Empty(h.AddedTickets);
        h.TicketOrderOperations.Verify(o => o.SaveIncomingPaymentAsync(It.IsAny<PaymentEntity>(), It.IsAny<CancellationToken>()), Times.Once);
        h.TicketOrderOperations.Verify(o => o.ConfirmOrderAndAddTicketsAsync(It.IsAny<OrderEntity>(), It.IsAny<PaymentEntity>(), It.IsAny<PaymentEntity>(), It.IsAny<IEnumerable<TicketEntity>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName = "UTCID08 (N) - Nhận đủ tiền -> Hoàn tất đơn, cập nhật payment và phát hành vé")]
    public async Task UTCID08_FullPayment_CompletesOrderAndIssuesTickets()
    {
        var userId = Guid.NewGuid();
        var ticketType = new TicketTypeEntity { Id = Guid.NewGuid(), TicketCategory = nameof(TicketCategoryEnum.VE_LUOT) };
        var detail = new OrderDetailEntity { Id = Guid.NewGuid(), OrderId = Guid.NewGuid(), ItemId = ticketType.Id, Quantity = 1 };
        var h = new Harness(userId: userId, details: [detail], ticketTypes: [ticketType]);
        detail.OrderId = h.Order.Id;
        h.Payments.Add(h.PendingPayment);

        var result = await h.Handle(h.Command(amount: 100, bankReference: "BANK-FULL"));

        Assert.True(result.Success);
        Assert.Equal("COMPLETED", h.Order.Status);
        Assert.Equal("Confirmed and tickets generated.", result.Message);
        Assert.Equal("COMPLETED", h.PendingPayment.Status);
        var receipt = Assert.Single(h.AddedPayments);
        Assert.Equal("BANK-FULL", receipt.TransactionRef);
        var issued = Assert.Single(h.AddedTickets);
        Assert.Equal(ticketType.Id, issued.TicketTypeId);
        Assert.Equal(userId, issued.UserId);
        Assert.Matches("^[0-9]{6}$", issued.QrCode);
        Assert.Equal(Now, issued.IssueDate);
        Assert.Equal(Now.AddHours(24), issued.ExpiryDate);
        Assert.Single(result.Tickets);
        h.TicketOrderOperations.Verify(o => o.ConfirmOrderAndAddTicketsAsync(h.Order, h.PendingPayment, It.IsAny<PaymentEntity>(), It.IsAny<IEnumerable<TicketEntity>>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName = "UTCID08B (N) - Vé lượt nhiều lượt -> Hạn sử dụng tối đa 90 ngày (3 tháng)")]
    public async Task UTCID08B_MultiEntryTicket_SetsExpiryDateToNinetyDays()
    {
        var userId = Guid.NewGuid();
        var ticketType = new TicketTypeEntity { Id = Guid.NewGuid(), TicketCategory = nameof(TicketCategoryEnum.VE_LUOT) };
        var detail = new OrderDetailEntity { Id = Guid.NewGuid(), OrderId = Guid.NewGuid(), ItemId = ticketType.Id, Quantity = 1, CustomEntries = 10 };
        var h = new Harness(userId: userId, details: [detail], ticketTypes: [ticketType]);
        detail.OrderId = h.Order.Id;
        h.Payments.Add(h.PendingPayment);

        var result = await h.Handle(h.Command(amount: 100, bankReference: "BANK-MULTI"));

        Assert.True(result.Success);
        var issued = Assert.Single(h.AddedTickets);
        Assert.Equal(10, issued.RemainingEntries);
        Assert.Equal(Now.AddDays(90), issued.ExpiryDate);
    }

    [Fact(DisplayName = "UTCID09 (N) - Đơn đã hoàn tất nhưng nhận thêm tiền -> Ghi nhận đối soát, không phát hành thêm vé")]
    public async Task UTCID09_CompletedOrder_RecordsLateReceiptWithoutIssuingTickets()
    {
        var h = new Harness(orderStatus: "COMPLETED"); h.Payments.Add(h.PendingPayment);

        var result = await h.Handle(h.Command(amount: 10, bankReference: "BANK-LATE"));

        Assert.True(result.Success);
        Assert.Equal("Order already completed. Incoming payment recorded.", result.Message);
        Assert.Single(h.AddedPayments);
        Assert.Empty(h.AddedTickets);
        Assert.Empty(result.Tickets);
        h.TicketOrderOperations.Verify(o => o.SaveIncomingPaymentAsync(It.IsAny<PaymentEntity>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName = "UTCID10 (N) - Đơn đã hủy nhưng nhận tiền -> Lưu đối soát, không phát hành vé")]
    public async Task UTCID10_CancelledOrder_RecordsLateReceiptWithoutIssuingTickets()
    {
        var h = new Harness(orderStatus: "CANCELLED"); h.Payments.Add(h.PendingPayment);

        var result = await h.Handle(h.Command(amount: 10, bankReference: "BANK-CANCELLED"));

        Assert.True(result.Success);
        Assert.Equal("Order cancelled. Incoming payment recorded for reconciliation; no tickets issued.", result.Message);
        Assert.Single(h.AddedPayments);
        Assert.Empty(h.AddedTickets);
        h.TicketOrderOperations.Verify(o => o.SaveIncomingPaymentAsync(It.IsAny<PaymentEntity>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName = "UTCID11 (N) - Hoàn tất đơn và khách có email -> Gửi email xác nhận kèm mã vé và lưu lịch sử")]
    public async Task UTCID11_CompletedOrder_SendsEmailWithTicketCodes_WhenUserHasEmail()
    {
        var userId = Guid.NewGuid();
        var ticketType = new TicketTypeEntity { Id = Guid.NewGuid(), Name = "Vé bơi ngày", TicketCategory = nameof(TicketCategoryEnum.VE_LUOT) };
        var detail = new OrderDetailEntity { Id = Guid.NewGuid(), OrderId = Guid.NewGuid(), ItemId = ticketType.Id, Quantity = 1 };
        var h = new Harness(userId: userId, details: [detail], ticketTypes: [ticketType]);
        detail.OrderId = h.Order.Id;
        h.Payments.Add(h.PendingPayment);

        var user = new User
        {
            Id = userId,
            Username = "customer1",
            Email = "customer@example.com",
            UserProfile = new UserProfile { UserId = userId, FullName = "Nguyễn Văn Test" }
        };
        h.UserOperations.Setup(u => u.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        var result = await h.Handle(h.Command(amount: 100, bankReference: "BANK-EMAIL"));

        Assert.True(result.Success);
        Assert.Equal("COMPLETED", h.Order.Status);
        var ticket = Assert.Single(h.AddedTickets);

        // Verify email was sent with recipient and ticket code
        h.EmailService.Verify(e => e.SendAsync(
            "customer@example.com",
            It.Is<string>(s => s.Contains("Xác nhận đặt vé thành công")),
            It.Is<string>(html => html.Contains(ticket.QrCode)
                               && html.Contains("Nguyễn Văn Test")
                               && html.Contains("api.qrserver.com")
                               && html.Contains("the-cua-toi")),
            It.IsAny<CancellationToken>()),
            Times.Once);

        // Verify history log was added
        h.EmailHistoryStore.Verify(s => s.AddLogAsync(
            It.Is<EmailHistoryItem>(item => item.Recipient == "customer@example.com" && item.TemplateType == "ticket_confirmation" && item.Status == "Thành công")),
            Times.Once);
    }

    [Fact(DisplayName = "UTCID12 (N) - Khách không có email -> Không gọi gửi email")]
    public async Task UTCID12_CompletedOrder_DoesNotSendEmail_WhenUserHasNoEmail()
    {
        var userId = Guid.NewGuid();
        var ticketType = new TicketTypeEntity { Id = Guid.NewGuid(), Name = "Vé bơi ngày", TicketCategory = nameof(TicketCategoryEnum.VE_LUOT) };
        var detail = new OrderDetailEntity { Id = Guid.NewGuid(), OrderId = Guid.NewGuid(), ItemId = ticketType.Id, Quantity = 1 };
        var h = new Harness(userId: userId, details: [detail], ticketTypes: [ticketType]);
        detail.OrderId = h.Order.Id;
        h.Payments.Add(h.PendingPayment);

        var user = new User { Id = userId, Username = "0988111222", Email = null };
        h.UserOperations.Setup(u => u.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        var result = await h.Handle(h.Command(amount: 100, bankReference: "BANK-NO-EMAIL"));

        Assert.True(result.Success);
        h.EmailService.Verify(e => e.SendAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        h.EmailHistoryStore.Verify(s => s.AddLogAsync(It.IsAny<EmailHistoryItem>()), Times.Never);
    }

    [Fact(DisplayName = "UTCID13 (E) - Gửi email gặp lỗi SMTP -> Bắt ngoại lệ, không làm sập xác nhận đơn")]
    public async Task UTCID13_CompletedOrder_EmailFailureDoesNotFailOrderConfirmation()
    {
        var userId = Guid.NewGuid();
        var ticketType = new TicketTypeEntity { Id = Guid.NewGuid(), Name = "Vé bơi ngày", TicketCategory = nameof(TicketCategoryEnum.VE_LUOT) };
        var detail = new OrderDetailEntity { Id = Guid.NewGuid(), OrderId = Guid.NewGuid(), ItemId = ticketType.Id, Quantity = 1 };
        var h = new Harness(userId: userId, details: [detail], ticketTypes: [ticketType]);
        detail.OrderId = h.Order.Id;
        h.Payments.Add(h.PendingPayment);

        var user = new User { Id = userId, Username = "customer1", Email = "customer@example.com" };
        h.UserOperations.Setup(u => u.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);
        h.EmailService.Setup(e => e.SendAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("SMTP connection timeout"));

        var result = await h.Handle(h.Command(amount: 100, bankReference: "BANK-FAIL-EMAIL"));

        // Order confirmation still succeeds
        Assert.True(result.Success);
        Assert.Equal("COMPLETED", h.Order.Status);
        Assert.Single(h.AddedTickets);
    }

    [Fact(DisplayName = "UTCID14 (N) - Có IServiceScopeFactory -> Gửi email chạy nền, webhook trả về ngay không chờ SMTP")]
    public async Task UTCID14_CompletedOrder_DispatchesEmailInBackground_WithoutBlockingWebhook()
    {
        var userId = Guid.NewGuid();
        var ticketType = new TicketTypeEntity { Id = Guid.NewGuid(), Name = "Vé bơi ngày", TicketCategory = nameof(TicketCategoryEnum.VE_LUOT) };
        var detail = new OrderDetailEntity { Id = Guid.NewGuid(), OrderId = Guid.NewGuid(), ItemId = ticketType.Id, Quantity = 1 };

        var emailStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowEmailFinish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var scopedUsers = new Mock<IUserOperations>();
        scopedUsers.Setup(u => u.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new User { Id = userId, Username = "customer1", Email = "customer@example.com" });

        var scopedEmail = new Mock<IEmailService>();
        scopedEmail.Setup(e => e.SendAsync("customer@example.com", It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                emailStarted.TrySetResult();
                await allowEmailFinish.Task;
            });

        var scopedProvider = new Mock<IServiceProvider>();
        scopedProvider.Setup(p => p.GetService(typeof(IUserOperations))).Returns(scopedUsers.Object);
        scopedProvider.Setup(p => p.GetService(typeof(IEmailService))).Returns(scopedEmail.Object);

        var scope = new Mock<IServiceScope>();
        scope.Setup(s => s.ServiceProvider).Returns(scopedProvider.Object);

        var scopeFactory = new Mock<IServiceScopeFactory>();
        scopeFactory.Setup(f => f.CreateScope()).Returns(scope.Object);

        var h = new Harness(userId: userId, details: [detail], ticketTypes: [ticketType], scopeFactory: scopeFactory.Object);
        detail.OrderId = h.Order.Id;
        h.Payments.Add(h.PendingPayment);

        var handleTask = h.Handle(h.Command(amount: 100, bankReference: "BANK-ASYNC-EMAIL"));
        var completedInTime = await Task.WhenAny(handleTask, Task.Delay(TimeSpan.FromSeconds(2)));
        Assert.Same(handleTask, completedInTime);

        var result = await handleTask;
        Assert.True(result.Success);
        Assert.Equal("COMPLETED", h.Order.Status);
        Assert.Single(h.AddedTickets);

        var startedInTime = await Task.WhenAny(emailStarted.Task, Task.Delay(TimeSpan.FromSeconds(2)));
        Assert.Same(emailStarted.Task, startedInTime);
        allowEmailFinish.TrySetResult();
    }

    private sealed class Harness
    {
        public readonly OrderEntity Order;
        public readonly PaymentEntity PendingPayment;
        public readonly List<PaymentEntity> Payments = [];
        public readonly List<PaymentEntity> AddedPayments = [];
        public readonly List<TicketEntity> AddedTickets = [];
        public readonly Mock<ITicketOrderOperations> TicketOrderOperations = new();
        public readonly Mock<IOrderPaymentOperations> Operations = new();
        public readonly Mock<IUserOperations> UserOperations = new();
        public readonly Mock<IEmailService> EmailService = new();
        public readonly Mock<IEmailHistoryStore> EmailHistoryStore = new();
        private readonly Mock<ITicketTypeOperations> _ticketTypes = new();
        private readonly IMemoryCache _cache = new MemoryCache(new MemoryCacheOptions());
        private readonly TimeProvider _time = new FixedTimeProvider(Now);

        private readonly bool _missingOrder;

        public Harness(OrderEntity? order = null, Guid? userId = null,
            IEnumerable<OrderDetailEntity>? details = null, IEnumerable<TicketTypeEntity>? ticketTypes = null,
            string orderStatus = "PENDING", bool missingOrder = false, IServiceScopeFactory? scopeFactory = null)
        {
            _missingOrder = missingOrder;
            Order = order ?? new OrderEntity { Id = Guid.NewGuid(), UserId = userId ?? Guid.NewGuid(), FinalAmount = 100, Status = orderStatus, CreatedAt = Now };
            PendingPayment = new PaymentEntity { Id = Guid.NewGuid(), OrderId = Order.Id, TransactionRef = "SP123456", PaymentMethod = "TRANSFER", Amount = Order.FinalAmount, Status = "PENDING", CreatedAt = Now };
            var detailRows = (details ?? []).ToList();
            var typeRows = (ticketTypes ?? []).ToList();

            TicketOrderOperations.Setup(o => o.GetPaymentByTransactionRefAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Returns((string txRef, CancellationToken _) => Task.FromResult(Payments.FirstOrDefault(p => p.TransactionRef == txRef)));
            TicketOrderOperations.Setup(o => o.GetPaymentByOrderAndRefAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Returns((Guid orderId, string txRef, CancellationToken _) => Task.FromResult(Payments.FirstOrDefault(p => p.OrderId == orderId && p.TransactionRef == txRef)));
            TicketOrderOperations.Setup(o => o.GetCompletedPaymentsByOrderIdAsync(It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
                .Returns((Guid orderId, Guid? excludeId, CancellationToken _) => Task.FromResult(Payments.Where(p => p.OrderId == orderId && p.Id != excludeId && p.Status == "COMPLETED").ToList()));
            TicketOrderOperations.Setup(o => o.GetTicketOrderDetailsByOrderIdsAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()))
                .Returns((IEnumerable<Guid> orderIds, CancellationToken _) =>
                {
                    var idSet = orderIds.ToHashSet();
                    return Task.FromResult(detailRows.Where(d => idSet.Contains(d.OrderId)).ToList());
                });
            TicketOrderOperations.Setup(o => o.TicketCodeExistsAsync(It.IsAny<string>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(false);

            TicketOrderOperations.Setup(o => o.SaveIncomingPaymentAsync(It.IsAny<PaymentEntity?>(), It.IsAny<CancellationToken>()))
                .Callback((PaymentEntity? p, CancellationToken _) => { if (p != null) AddedPayments.Add(p); })
                .Returns(Task.CompletedTask);
            TicketOrderOperations.Setup(o => o.UpdateOrderWithPaymentAsync(It.IsAny<OrderEntity>(), It.IsAny<PaymentEntity?>(), It.IsAny<CancellationToken>()))
                .Callback((OrderEntity _, PaymentEntity? p, CancellationToken _) => { if (p != null) AddedPayments.Add(p); })
                .Returns(Task.CompletedTask);
            TicketOrderOperations.Setup(o => o.ConfirmOrderAndAddTicketsAsync(It.IsAny<OrderEntity>(), It.IsAny<PaymentEntity>(), It.IsAny<PaymentEntity?>(), It.IsAny<IEnumerable<TicketEntity>>(), It.IsAny<CancellationToken>()))
                .Callback((OrderEntity _, PaymentEntity _, PaymentEntity? bankPayment, IEnumerable<TicketEntity> tickets, CancellationToken _) =>
                {
                    if (bankPayment != null) AddedPayments.Add(bankPayment);
                    AddedTickets.AddRange(tickets);
                })
                .Returns(Task.CompletedTask);
            TicketOrderOperations.Setup(o => o.SaveChangesAsync(It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);

            Operations.Setup(o => o.ExecuteLockedAsync(It.IsAny<Guid>(), It.IsAny<Func<OrderEntity?, CancellationToken, Task<ConfirmPendingOrderResponse>>>(), It.IsAny<CancellationToken>()))
                .Returns((Guid _, Func<OrderEntity?, CancellationToken, Task<ConfirmPendingOrderResponse>> action, CancellationToken token) => action(_missingOrder ? null : Order, token));

            _ticketTypes.Setup(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .Returns((Guid id, CancellationToken _) => Task.FromResult(typeRows.FirstOrDefault(t => t.Id == id)));

            Handler = new ConfirmPendingOrderHandler(_ticketTypes.Object, TicketOrderOperations.Object, Operations.Object, _cache, _time, UserOperations.Object, EmailService.Object, EmailHistoryStore.Object, scopeFactory: scopeFactory);
        }

        public ConfirmPendingOrderHandler Handler { get; }
        public void AddPayment(PaymentEntity payment) => Payments.Add(payment);
        public void AddPayments(IEnumerable<PaymentEntity> payments) => Payments.AddRange(payments);
        public Task<ConfirmPendingOrderResponse> Handle(ConfirmPendingOrderCommand command) => Handler.Handle(command, default);
        public ConfirmPendingOrderCommand Command(decimal amount, string? bankReference = null) => new()
        { TransactionRef = PendingPayment.TransactionRef!, ActualAmount = amount, BankReferenceCode = bankReference };
    }

    private sealed class FixedTimeProvider(DateTime utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(DateTime.SpecifyKind(utcNow, DateTimeKind.Utc));
    }
}
