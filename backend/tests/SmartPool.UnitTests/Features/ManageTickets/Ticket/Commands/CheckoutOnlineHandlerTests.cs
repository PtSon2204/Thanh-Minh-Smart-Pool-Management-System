using System.Linq.Expressions;
using MediatR;
using Moq;
using SmartPool.Application.Common.Helpers;
using SmartPool.Application.Features.ManageTickets.Ticket.Commands.CheckoutOnline;
using SmartPool.Application.Features.ManageTickets.Ticket.Commands.ConfirmPendingOrder;
using SmartPool.Application.Features.ManageTickets.Ticket.DTOs;
using SmartPool.Application.Interfaces.Repositories;
using SmartPool.Domain.Entities;
using SmartPool.Domain.Enums;
using TicketTypeEntity = SmartPool.Domain.Entities.TicketType;

namespace SmartPool.UnitTests.Features.ManageTickets.Ticket.Commands;

public class CheckoutOnlineHandlerTests
{
    private static readonly DateTime Now = new(2026, 10, 20, 5, 0, 0, DateTimeKind.Utc);

    [Fact(DisplayName = "UTCID01 (B) - Giỏ hàng null/rỗng hoặc Quantity không dương -> Báo lỗi trước khi truy vấn")]
    public async Task InvalidCart_ThrowsBeforeRepositoryReadsOrWrites()
    {
        var harness = new Harness();

        var emptyError = await Assert.ThrowsAsync<ArgumentException>(() => harness.Checkout(new() { Items = [] }));
        var nullError = await Assert.ThrowsAsync<ArgumentException>(() => harness.Checkout(new() { Items = null! }));
        var zeroError = await Assert.ThrowsAsync<ArgumentException>(() => harness.Checkout(harness.Command(quantity: 0)));
        var negativeError = await Assert.ThrowsAsync<ArgumentException>(() => harness.Checkout(harness.Command(quantity: -1)));

        Assert.All(new[] { emptyError, nullError, zeroError, negativeError }, error =>
            Assert.Equal("Giỏ hàng phải có vé với số lượng lớn hơn 0.", error.Message));
        harness.TicketTypes.Verify(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        harness.TicketOrderOperations.Verify(r => r.CreateOrderAsync(It.IsAny<Order>(), It.IsAny<IEnumerable<OrderDetail>>(), It.IsAny<Payment>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName = "UTCID02 (N) - Khách đặt 1 vé online không voucher -> Tạo đơn chờ chuyển khoản")]
    public async Task SingleTicket_WithoutVoucher_CreatesPendingTransferOrder()
    {
        var userId = Guid.NewGuid();
        var harness = new Harness();

        var response = await harness.Checkout(harness.Command(userId: userId));

        Assert.True(response.Success);
        Assert.Equal("PENDING", response.Status);
        Assert.Equal(500_000m, response.Subtotal);
        Assert.Equal(0m, response.DiscountAmount);
        Assert.Equal(500_000m, response.FinalAmount);
        Assert.Equal(500_000m, response.RemainingAmount);
        Assert.Equal(500_000m, response.TotalAmount);
        Assert.Empty(response.Tickets);
        Assert.Matches("^SP[0-9A-F]{6}$", response.TransactionRef);
        Assert.Equal(Now.Add(OnlineOrderPaymentPolicy.Lifetime), response.ExpiresAtUtc);
        Assert.Equal(Now, response.ServerTimeUtc);
        Assert.Equal(userId, Assert.Single(harness.CreatedOrders).UserId);
        Assert.Equal("PENDING", harness.CreatedOrders[0].Status);
        Assert.Equal("TRANSFER", Assert.Single(harness.CreatedPayments).PaymentMethod);
        Assert.Equal("PENDING", harness.CreatedPayments[0].Status);
        Assert.Equal(response.OrderId, harness.CreatedPayments[0].OrderId);
        harness.Sender.Verify(s => s.Send(It.IsAny<ConfirmPendingOrderCommand>(), It.IsAny<CancellationToken>()), Times.Never);
        harness.TicketOrderOperations.Verify(r => r.CreateOrderAsync(It.IsAny<Order>(), It.IsAny<IEnumerable<OrderDetail>>(), It.IsAny<Payment>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName = "UTCID03 (N) - Giỏ hàng có nhiều loại vé -> Tính tổng và tạo chi tiết đúng số lượng")]
    public async Task MultipleTicketTypes_CalculatesSubtotalAndCreatesMatchingDetails()
    {
        var harness = new Harness(secondTicketType: CreateTicketType("Vé lượt online", 100_000m));
        var command = harness.Command(quantity: 2);
        command.Items.Add(new CheckoutItemDto { TicketTypeId = harness.SecondTicketTypeId, Quantity = 3 });

        var response = await harness.Checkout(command);

        Assert.Equal(1_300_000m, response.Subtotal);
        Assert.Equal(1_300_000m, response.FinalAmount);
        Assert.Equal(2, response.Items.Count);
        Assert.Equal(1_000_000m, response.Items[0].LineTotal);
        Assert.Equal(300_000m, response.Items[1].LineTotal);
        Assert.Equal(2, harness.CreatedDetails.Count);
        Assert.Contains(harness.CreatedDetails, d => d.ItemId == harness.FirstTicketTypeId && d.Quantity == 2 && d.UnitPrice == 500_000m);
        Assert.Contains(harness.CreatedDetails, d => d.ItemId == harness.SecondTicketTypeId && d.Quantity == 3 && d.UnitPrice == 100_000m);
    }

    [Fact(DisplayName = "UTCID04 (A) - TicketTypeId không tồn tại -> Báo lỗi và không tạo đơn")]
    public async Task MissingTicketType_ThrowsWithoutSavingOrder()
    {
        var harness = new Harness(ticketTypeMissing: true);

        await Assert.ThrowsAsync<KeyNotFoundException>(() => harness.Checkout(harness.Command()));

        Assert.Empty(harness.CreatedOrders);
        Assert.Empty(harness.CreatedPayments);
        harness.TicketOrderOperations.Verify(r => r.CreateOrderAsync(It.IsAny<Order>(), It.IsAny<IEnumerable<OrderDetail>>(), It.IsAny<Payment>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName = "UTCID05 (A) - Loại vé bị khóa -> Báo lỗi và không tạo đơn")]
    public async Task InactiveTicketType_ThrowsWithoutSavingOrder()
    {
        var harness = new Harness(firstTicketType: CreateTicketType("Vé tháng đã khóa", 500_000m, active: false));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => harness.Checkout(harness.Command()));

        Assert.Contains("đang bị khóa", error.Message);
        Assert.Empty(harness.CreatedOrders);
        harness.TicketOrderOperations.Verify(r => r.CreateOrderAsync(It.IsAny<Order>(), It.IsAny<IEnumerable<OrderDetail>>(), It.IsAny<Payment>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName = "UTCID06 (A) - Voucher không hợp lệ hoặc hết hạn -> Báo lỗi và không lưu")]
    public async Task InvalidVoucher_ThrowsWithoutSavingOrder()
    {
        var harness = new Harness();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => harness.Checkout(
            harness.Command(voucherCode: "SAI")));

        Assert.Contains("không hợp lệ hoặc đã hết hạn", error.Message);
        Assert.Empty(harness.CreatedOrders);
        harness.TicketOrderOperations.Verify(r => r.CreateOrderAsync(It.IsAny<Order>(), It.IsAny<IEnumerable<OrderDetail>>(), It.IsAny<Payment>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName = "UTCID07 (A) - Tổng đơn thấp hơn MinOrderValue -> Báo lỗi và không lưu")]
    public async Task BelowVoucherMinimum_ThrowsWithoutSavingOrder()
    {
        var voucher = ValidVoucher("GIAM20", "PERCENTAGE", 20m);
        voucher.MinOrderValue = 600_000m;
        var harness = new Harness(voucher: voucher);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => harness.Checkout(
            harness.Command(voucherCode: "GIAM20")));

        Assert.Contains("Đơn hàng tối thiểu", error.Message);
        Assert.Empty(harness.CreatedOrders);
        harness.TicketOrderOperations.Verify(r => r.CreateOrderAsync(It.IsAny<Order>(), It.IsAny<IEnumerable<OrderDetail>>(), It.IsAny<Payment>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName = "UTCID08 (N) - Voucher phần trăm hợp lệ -> Cập nhật đúng số tiền giảm và còn phải thanh toán")]
    public async Task PercentageVoucher_CalculatesDiscountAndRemainingAmount()
    {
        var harness = new Harness(voucher: ValidVoucher("GIAM20", "PERCENTAGE", 20m));

        var response = await harness.Checkout(harness.Command(voucherCode: " giam20 "));

        Assert.Equal(500_000m, response.Subtotal);
        Assert.Equal(100_000m, response.DiscountAmount);
        Assert.Equal(400_000m, response.FinalAmount);
        Assert.Equal(400_000m, response.RemainingAmount);
        Assert.Equal(400_000m, response.TotalAmount);
        Assert.Equal("PENDING", response.Status);
        Assert.Equal(harness.VoucherId, Assert.Single(harness.CreatedOrders).VoucherId);
        Assert.Equal(400_000m, Assert.Single(harness.CreatedPayments).Amount);
        harness.Sender.Verify(s => s.Send(It.IsAny<ConfirmPendingOrderCommand>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName = "UTCID09 (N) - Voucher giảm tiền hợp lệ dưới tổng đơn -> Giữ trạng thái chờ thanh toán")]
    public async Task FixedVoucherBelowTotal_CreatesPendingOrderForBalance()
    {
        var harness = new Harness(voucher: ValidVoucher("GIAM50K", "FIXED_AMOUNT", 50_000m));

        var response = await harness.Checkout(harness.Command(voucherCode: "GIAM50K"));

        Assert.Equal(500_000m, response.Subtotal);
        Assert.Equal(50_000m, response.DiscountAmount);
        Assert.Equal(450_000m, response.FinalAmount);
        Assert.Equal(450_000m, response.RemainingAmount);
        Assert.Equal("PENDING", response.Status);
        Assert.Equal(450_000m, Assert.Single(harness.CreatedPayments).Amount);
    }

    [Fact(DisplayName = "UTCID10 (B) - Voucher giảm bằng hoặc vượt tổng đơn -> Gọi xác nhận thanh toán 0đ và trả đơn hoàn tất")]
    public async Task FullyDiscountedOrder_ConfirmsZeroAmountAndReturnsCompletedResponse()
    {
        var ticket = new TicketInfo { Id = Guid.NewGuid(), QrCode = "123456", TicketCategory = "VE_THANG" };
        var confirmation = new ConfirmPendingOrderResponse { Success = true, Tickets = [ticket] };
        var harness = new Harness(voucher: ValidVoucher("FREE", "FIXED_AMOUNT", 600_000m), confirmation: confirmation);

        var response = await harness.Checkout(harness.Command(voucherCode: "FREE"));

        Assert.Equal(500_000m, response.Subtotal);
        Assert.Equal(500_000m, response.DiscountAmount);
        Assert.Equal(0m, response.FinalAmount);
        Assert.Equal(0m, response.RemainingAmount);
        Assert.Equal("COMPLETED", response.Status);
        Assert.Equal(ticket.Id, Assert.Single(response.Tickets).Id);
        Assert.Equal(0m, Assert.Single(harness.CreatedPayments).Amount);
        harness.Sender.Verify(s => s.Send(It.Is<ConfirmPendingOrderCommand>(c =>
            c.ActualAmount == 0 && c.TransactionRef == response.TransactionRef), It.IsAny<CancellationToken>()), Times.Once);
        harness.TicketOrderOperations.Verify(r => r.CreateOrderAsync(It.IsAny<Order>(), It.IsAny<IEnumerable<OrderDetail>>(), It.IsAny<Payment>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName = "UTCID11 (A) - Xác nhận đơn 0đ thất bại -> Ném lỗi sau khi lưu đơn chờ")]
    public async Task FailedZeroAmountConfirmation_ThrowsAfterInitialSave()
    {
        var harness = new Harness(voucher: ValidVoucher("FREE", "FIXED_AMOUNT", 500_000m),
            confirmation: new ConfirmPendingOrderResponse { Success = false, Message = "Confirmation rejected." });

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => harness.Checkout(
            harness.Command(voucherCode: "FREE")));

        Assert.Equal("Confirmation rejected.", error.Message);
        Assert.Single(harness.CreatedOrders);
        Assert.Single(harness.CreatedPayments);
        harness.TicketOrderOperations.Verify(r => r.CreateOrderAsync(It.IsAny<Order>(), It.IsAny<IEnumerable<OrderDetail>>(), It.IsAny<Payment>(), It.IsAny<CancellationToken>()), Times.Once);
        harness.Sender.Verify(s => s.Send(It.IsAny<ConfirmPendingOrderCommand>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName = "UTCID09 (N) - Vé lượt không yêu cầu họ tên trong hồ sơ -> Cho phép thanh toán thành công")]
    public async Task SingleTicket_WithoutProfile_Succeeds()
    {
        var singleTicketType = new TicketTypeEntity
        {
            Id = Guid.NewGuid(),
            Name = "Vé lượt người lớn",
            TicketCategory = TicketCategoryEnum.VE_LUOT.ToString(),
            Price = 50_000m,
            IsActive = true
        };
        var harness = new Harness(firstTicketType: singleTicketType, userProfileMissing: true);

        var response = await harness.Checkout(harness.Command());

        Assert.True(response.Success);
        Assert.Equal("PENDING", response.Status);
        Assert.Equal(50_000m, response.FinalAmount);
        harness.TicketOrderOperations.Verify(r => r.CreateOrderAsync(It.IsAny<Order>(), It.IsAny<IEnumerable<OrderDetail>>(), It.IsAny<Payment>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName = "UTCID10 (N) - Vé tháng không cần kiểm tra hồ sơ vẫn cho phép tạo đơn")]
    public async Task MonthlyTicket_WithoutProfile_Succeeds()
    {
        var harness = new Harness(userProfileMissing: true);

        var response = await harness.Checkout(harness.Command());

        Assert.True(response.Success);
        Assert.Equal("PENDING", response.Status);
        harness.TicketOrderOperations.Verify(r => r.CreateOrderAsync(It.IsAny<Order>(), It.IsAny<IEnumerable<OrderDetail>>(), It.IsAny<Payment>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName = "UTCID12 (N) - Vé tháng với họ tên hợp lệ -> Cho phép tạo đơn")]
    public async Task MonthlyTicket_WithValidFullName_Succeeds()
    {
        var profile = new UserProfile { UserId = Guid.NewGuid(), FullName = "Trần Thị B" };
        var harness = new Harness(userProfile: profile);

        var response = await harness.Checkout(harness.Command());

        Assert.True(response.Success);
        Assert.Equal("PENDING", response.Status);
        harness.TicketOrderOperations.Verify(r => r.CreateOrderAsync(It.IsAny<Order>(), It.IsAny<IEnumerable<OrderDetail>>(), It.IsAny<Payment>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName = "UTCID13 (N) - Giỏ hỗn hợp vé lượt + vé tháng không cần check họ tên -> Tạo đúng 1 đơn chung")]
    public async Task MixedTickets_WithoutFullName_CreatesSingleOrder()
    {
        var monthlyType = CreateTicketType("Vé tháng", 300_000m);
        var singleType = new TicketTypeEntity
        {
            Id = Guid.NewGuid(),
            Name = "Vé lượt",
            TicketCategory = TicketCategoryEnum.VE_LUOT.ToString(),
            Price = 50_000m,
            IsActive = true
        };
        var harness = new Harness(firstTicketType: monthlyType, secondTicketType: singleType, userProfileMissing: true);
        var command = new CheckoutOnlineCommand
        {
            UserId = Guid.NewGuid(),
            Items =
            [
                new CheckoutItemDto { TicketTypeId = monthlyType.Id, Quantity = 1 },
                new CheckoutItemDto { TicketTypeId = singleType.Id, Quantity = 2 }
            ]
        };

        var response = await harness.Checkout(command);

        Assert.True(response.Success);
        Assert.Equal("PENDING", response.Status);
        Assert.Equal(400_000m, response.FinalAmount);
        harness.TicketOrderOperations.Verify(r => r.CreateOrderAsync(It.IsAny<Order>(), It.IsAny<IEnumerable<OrderDetail>>(), It.IsAny<Payment>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName = "UTCID14 (N) - Giỏ hỗn hợp vé lượt + vé tháng có họ tên hợp lệ -> Tạo đúng 1 đơn chung")]
    public async Task MixedTickets_WithValidFullName_CreatesSingleOrder()
    {
        var monthlyType = CreateTicketType("Vé tháng", 300_000m);
        var singleType = new TicketTypeEntity
        {
            Id = Guid.NewGuid(),
            Name = "Vé lượt",
            TicketCategory = TicketCategoryEnum.VE_LUOT.ToString(),
            Price = 50_000m,
            IsActive = true
        };
        var profile = new UserProfile { UserId = Guid.NewGuid(), FullName = "Lê Văn C" };
        var harness = new Harness(firstTicketType: monthlyType, secondTicketType: singleType, userProfile: profile);
        var command = new CheckoutOnlineCommand
        {
            UserId = Guid.NewGuid(),
            Items =
            [
                new CheckoutItemDto { TicketTypeId = monthlyType.Id, Quantity = 1 },
                new CheckoutItemDto { TicketTypeId = singleType.Id, Quantity = 2 }
            ]
        };

        var response = await harness.Checkout(command);

        Assert.True(response.Success);
        Assert.Equal(400_000m, response.FinalAmount);
        Assert.Single(harness.CreatedOrders);
        Assert.Equal(2, harness.CreatedDetails.Count);
        Assert.Single(harness.CreatedPayments);
    }

    [Fact(DisplayName = "UTCID15 (B) - Số lượng vé vượt quá 60 -> Báo lỗi tiếng Việt và không tạo đơn")]
    public async Task QuantityAboveSixty_ThrowsAndDoesNotCreateOrder()
    {
        var harness = new Harness(firstTicketType: CreateSingleTicketType("Vé lượt", 20_000m));

        var error = await Assert.ThrowsAsync<ArgumentException>(() => harness.Checkout(harness.Command(quantity: 61)));

        Assert.Contains("60 vé", error.Message);
        Assert.Empty(harness.CreatedOrders);
    }

    [Theory(DisplayName = "UTCID16 (B) - Số lượt vào bể nhỏ hơn 1 hoặc lớn hơn 60 -> Báo lỗi và không tạo đơn")]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(61)]
    [InlineData(999)]
    public async Task RequestedEntriesOutOfRange_ThrowsAndDoesNotCreateOrder(int entries)
    {
        var harness = new Harness(firstTicketType: CreateSingleTicketType("Vé lượt", 20_000m));
        var command = new CheckoutOnlineCommand
        {
            UserId = Guid.NewGuid(),
            Items = [new CheckoutItemDto { TicketTypeId = harness.FirstTicketTypeId, Quantity = 1, RequestedEntries = entries }]
        };

        var error = await Assert.ThrowsAsync<ArgumentException>(() => harness.Checkout(command));

        Assert.Contains("1 đến 60 lượt", error.Message);
        Assert.Empty(harness.CreatedOrders);
    }

    [Fact(DisplayName = "UTCID17 (A) - Tổng đơn vượt quá 500.000.000đ -> Báo lỗi rõ ràng, không tạo đơn")]
    public async Task OrderTotalAboveLimit_ThrowsFriendlyMessage()
    {
        var harness = new Harness(firstTicketType: CreateSingleTicketType("Vé giá rất cao", 100_000_000m));
        var command = new CheckoutOnlineCommand
        {
            UserId = Guid.NewGuid(),
            Items = [new CheckoutItemDto { TicketTypeId = harness.FirstTicketTypeId, Quantity = 1, RequestedEntries = 6 }]
        };

        var error = await Assert.ThrowsAsync<ArgumentException>(() => harness.Checkout(command));

        Assert.Contains("vượt quá giới hạn thanh toán", error.Message);
        Assert.Empty(harness.CreatedOrders);
    }

    [Fact(DisplayName = "UTCID18 (B) - Biên hợp lệ: 60 vé × 60 lượt (dưới 500tr) -> Tạo đơn thành công")]
    public async Task BoundarySixtyTicketsSixtyEntries_SucceedsWithinAmountLimit()
    {
        var harness = new Harness(firstTicketType: CreateSingleTicketType("Vé lượt", 30_000m));
        var command = new CheckoutOnlineCommand
        {
            UserId = Guid.NewGuid(),
            Items = [new CheckoutItemDto { TicketTypeId = harness.FirstTicketTypeId, Quantity = 60, RequestedEntries = 60 }]
        };

        var response = await harness.Checkout(command);

        Assert.True(response.Success);
        Assert.Equal(108_000_000m, response.FinalAmount);
        Assert.Single(harness.CreatedOrders);
    }

    [Fact(DisplayName = "UTCID19 (N) - Cùng loại vé lượt nhưng khác số lượt -> Giữ nguyên từng dòng và trả về CustomEntries")]
    public async Task SameSingleTicketTypeWithDifferentEntries_ReturnsSeparateItemsWithCustomEntries()
    {
        var harness = new Harness(firstTicketType: CreateSingleTicketType("Vé lượt (trẻ em)", 30_000m));
        var command = new CheckoutOnlineCommand
        {
            UserId = Guid.NewGuid(),
            Items =
            [
                new CheckoutItemDto { TicketTypeId = harness.FirstTicketTypeId, Quantity = 1, RequestedEntries = 3 },
                new CheckoutItemDto { TicketTypeId = harness.FirstTicketTypeId, Quantity = 1, RequestedEntries = 2 }
            ]
        };

        var response = await harness.Checkout(command);

        Assert.True(response.Success);
        Assert.Equal(150_000m, response.FinalAmount);
        Assert.Equal(new int?[] { 3, 2 }, response.Items.Select(i => i.CustomEntries).ToArray());
        Assert.Equal(new int?[] { 3, 2 }, harness.CreatedDetails.Select(d => d.CustomEntries).ToArray());
    }

    private static TicketTypeEntity CreateSingleTicketType(string name, decimal price, bool active = true) => new()
    {
        Id = Guid.NewGuid(), Name = name, TicketCategory = TicketCategoryEnum.VE_LUOT.ToString(),
        Price = price, IsActive = active
    };

    private static TicketTypeEntity CreateTicketType(string name, decimal price, bool active = true) => new()
    {
        Id = Guid.NewGuid(), Name = name, TicketCategory = TicketCategoryEnum.VE_THANG.ToString(),
        Price = price, IsActive = active
    };

    private static Voucher ValidVoucher(string code, string discountType, decimal discountValue) => new()
    {
        Id = Guid.NewGuid(), Code = code, DiscountType = discountType, DiscountValue = discountValue,
        StartDate = Now.AddDays(-1), EndDate = Now.AddDays(1), IsActive = true, IsDeleted = false
    };

    private sealed class Harness
    {
        private readonly Dictionary<Guid, TicketTypeEntity> ticketTypesById = [];
        public Mock<ITicketTypeOperations> TicketTypes { get; } = new();
        public Mock<IVoucherOperations> Vouchers { get; } = new();
        public Mock<ITicketOrderOperations> TicketOrderOperations { get; } = new();
        public Mock<IUserOperations> UserOperations { get; } = new();
        public Mock<ISender> Sender { get; } = new();
        public List<Order> CreatedOrders { get; } = [];
        public List<OrderDetail> CreatedDetails { get; } = [];
        public List<Payment> CreatedPayments { get; } = [];
        public Guid FirstTicketTypeId { get; }
        public Guid SecondTicketTypeId { get; }
        public Guid? VoucherId { get; }

        public Harness(TicketTypeEntity? firstTicketType = null, TicketTypeEntity? secondTicketType = null,
            Voucher? voucher = null, ConfirmPendingOrderResponse? confirmation = null, bool ticketTypeMissing = false,
            UserProfile? userProfile = null, bool userProfileMissing = false)
        {
            var first = ticketTypeMissing ? null : firstTicketType ?? CreateTicketType("Vé tháng online", 500_000m);
            FirstTicketTypeId = first?.Id ?? Guid.NewGuid();
            if (first != null) ticketTypesById[first.Id] = first;
            if (secondTicketType != null) ticketTypesById[secondTicketType.Id] = secondTicketType;
            SecondTicketTypeId = secondTicketType?.Id ?? Guid.Empty;
            VoucherId = voucher?.Id;

            TicketTypes.Setup(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .Returns((Guid id, CancellationToken _) => Task.FromResult(ticketTypesById.GetValueOrDefault(id)));
            Vouchers.Setup(r => r.GetUsableVoucherByCodeAsync(It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
                .Returns((string code, DateTime _, CancellationToken _) =>
                    Task.FromResult(voucher != null && string.Equals(voucher.Code, code.Trim(), StringComparison.OrdinalIgnoreCase) && voucher.IsActive == true && voucher.IsDeleted != true ? voucher : null));
            UserOperations.Setup(r => r.GetUserProfileByUserIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(userProfileMissing ? null : userProfile ?? new UserProfile { FullName = "Nguyễn Văn Test" });
            TicketOrderOperations.Setup(r => r.CreateOrderAsync(It.IsAny<Order>(), It.IsAny<IEnumerable<OrderDetail>>(), It.IsAny<Payment>(), It.IsAny<CancellationToken>()))
                .Callback((Order order, IEnumerable<OrderDetail> details, Payment payment, CancellationToken _) =>
                {
                    CreatedOrders.Add(order);
                    CreatedDetails.AddRange(details);
                    CreatedPayments.Add(payment);
                }).Returns(Task.CompletedTask);

            if (confirmation != null)
                Sender.Setup(s => s.Send(It.IsAny<ConfirmPendingOrderCommand>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(confirmation);
        }

        public CheckoutOnlineCommand Command(int quantity = 1, Guid? userId = null, string? voucherCode = null) => new()
        {
            UserId = userId ?? Guid.NewGuid(), VoucherCode = voucherCode,
            Items = [new CheckoutItemDto { TicketTypeId = FirstTicketTypeId, Quantity = quantity }]
        };

        public Task<CheckoutOnlineResponse> Checkout(CheckoutOnlineCommand command) =>
            new CheckoutOnlineHandler(TicketTypes.Object, TicketOrderOperations.Object,
                Vouchers.Object, UserOperations.Object, new FixedTimeProvider(Now), Sender.Object)
                .Handle(command, CancellationToken.None);
    }

    private sealed class FixedTimeProvider(DateTime now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(now);
    }
}
