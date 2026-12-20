using AutoMapper;
using Moq;
using SmartPool.Application.Features.ManageTickets.TicketType.Commands.CreateTicketType;
using SmartPool.Application.Interfaces.Repositories;
using SmartPool.Domain.Enums;
using TicketTypeEntity = SmartPool.Domain.Entities.TicketType;

namespace SmartPool.UnitTests.Features.ManageTickets.TicketType.Commands
{
    public class CreateTicketTypeTests
    {
        private readonly Mock<ITicketTypeOperations> _mockOperations;
        private readonly Mock<IMapper> _mockMapper;
        private readonly CreateTicketTypeHandler _handler;

        public CreateTicketTypeTests()
        {
            _mockOperations = new Mock<ITicketTypeOperations>();
            _mockMapper = new Mock<IMapper>();
            _handler = new CreateTicketTypeHandler(_mockOperations.Object, _mockMapper.Object);
        }

        [Fact(DisplayName = "UTCID01 (N) - Tạo vé hợp lệ -> Lưu loại vé và trả về thông tin vé")]
        public async Task Handle_ValidRequest_ShouldAddEntityAndReturnResponse()
        {
            // Arrange
            var command = new CreateTicketTypeCommand
            {
                Name = "Vé tháng VIP",
                TicketCategory = TicketCategoryEnum.VE_THANG,
                Price = 500000,
                DurationDays = 30
            };

            // Giả lập Operations.AddAsync lưu lại đối tượng được truyền vào
            TicketTypeEntity? addedEntity = null;
            _mockOperations.Setup(r => r.AddAsync(It.IsAny<TicketTypeEntity>(), It.IsAny<CancellationToken>()))
                           .Callback<TicketTypeEntity, CancellationToken>((entity, ct) => addedEntity = entity)
                           .Returns(Task.CompletedTask);

            // Giả lập Mapper trả về DTO
            var expectedResponse = new CreateTicketTypeResponse
            {
                Name = "Vé tháng VIP",
                TicketCategory = TicketCategoryEnum.VE_THANG,
                Price = 500000,
                DurationDays = 30
            };
            _mockMapper.Setup(m => m.Map<CreateTicketTypeResponse>(It.IsAny<TicketTypeEntity>()))
                       .Returns(expectedResponse);

            // Act
            var result = await _handler.Handle(command, CancellationToken.None);

            // Assert
            _mockOperations.Verify(r => r.AddAsync(It.IsAny<TicketTypeEntity>(), It.IsAny<CancellationToken>()), Times.Once);

            Assert.NotNull(addedEntity);
            Assert.Equal("Vé tháng VIP", addedEntity.Name);
            Assert.Equal("VE_THANG", addedEntity.TicketCategory);
            Assert.Equal(500000, addedEntity.Price);
            Assert.Equal(30, addedEntity.DurationDays);

            //response
            Assert.NotNull(result);
            Assert.Equal("Vé tháng VIP", result.Name);
            Assert.Equal(TicketCategoryEnum.VE_THANG, result.TicketCategory);
            Assert.Equal(500000, result.Price);
            Assert.Equal(30, result.DurationDays);
        }

        [Fact(DisplayName = "UTCID02 (A) - Repository gặp lỗi -> Trả lỗi và không gọi lưu thay đổi")]
        public async Task Handle_WhenDatabaseThrowsException_ShouldThrowException()
        {
            // Arrange
            var command = new CreateTicketTypeCommand
            {
                Name = "Vé tháng VIP",
                TicketCategory = TicketCategoryEnum.VE_THANG,
                Price = 500000
            };

            // Giả lập Operations ném ra lỗi (ví dụ: đứt kết nối mạng / lỗi DB)
            _mockOperations.Setup(r => r.AddAsync(It.IsAny<TicketTypeEntity>(), It.IsAny<CancellationToken>()))
                           .ThrowsAsync(new Exception("Database connection failed"));

            // Act & Assert
            var exception = await Assert.ThrowsAsync<Exception>(() => _handler.Handle(command, CancellationToken.None));
            Assert.Equal("Database connection failed", exception.Message);
        }

        [Fact(DisplayName = "UTCID03 (N) - Tên tiếng Việt có dấu và số -> Hợp lệ")]
        public void Validate_VietnameseName()
        {
            var command = ValidCommand();
            command.Name = "Vé tháng 30 ngày";

            var result = new CreateTicketTypeValidator().Validate(command);

            Assert.True(result.IsValid);
        }

        [Fact(DisplayName = "UTCID04 (N) - Tên tiếng Việt dùng dấu Unicode tổ hợp -> Hợp lệ")]
        public void Validate_DecomposedVietnameseName()
        {
            var command = ValidCommand();
            command.Name = "Ve\u0301 lu\u031bo\u0323t 1";

            var result = new CreateTicketTypeValidator().Validate(command);

            Assert.True(result.IsValid);
        }

        [Fact(DisplayName = "UTCID05 (B) - Tên đúng 30 ký tự -> Hợp lệ")]
        public void Validate_NameAtLimit()
        {
            var command = ValidCommand();
            command.Name = new string('A', 30);

            var result = new CreateTicketTypeValidator().Validate(command);

            Assert.True(result.IsValid);
        }

        [Fact(DisplayName = "UTCID06 (B) - Tên 31 ký tự -> Báo lỗi Name")]
        public void Validate_NameOverLimit()
        {
            var command = ValidCommand();
            command.Name = new string('A', 31);

            var result = new CreateTicketTypeValidator().Validate(command);

            Assert.False(result.IsValid);
            Assert.Contains(result.Errors, error => error.PropertyName == "Name");
        }

        [Fact(DisplayName = "UTCID07 (N) - Tên chứa dấu ngoặc -> Hợp lệ")]
        public void Validate_NameWithParentheses()
        {
            var command = ValidCommand();
            command.Name = "Vé tháng (30 ngày)";

            var result = new CreateTicketTypeValidator().Validate(command);

            Assert.True(result.IsValid);
        }

        [Fact(DisplayName = "UTCID08 (A) - Tên chứa ký tự đặc biệt -> Báo lỗi Name")]
        public void Validate_NameWithSpecialCharacters()
        {
            var command = ValidCommand();
            command.Name = "/*/--*";

            var result = new CreateTicketTypeValidator().Validate(command);

            Assert.False(result.IsValid);
            Assert.Contains(result.Errors, error => error.PropertyName == "Name");
        }

        [Fact(DisplayName = "UTCID09 (A) - Tên chứa dấu gạch dưới -> Báo lỗi Name")]
        public void Validate_NameWithUnderscore()
        {
            var command = ValidCommand();
            command.Name = "Vé_123";

            var result = new CreateTicketTypeValidator().Validate(command);

            Assert.False(result.IsValid);
            Assert.Contains(result.Errors, error => error.PropertyName == "Name");
        }

        [Fact(DisplayName = "UTCID10 (A) - Tên chứa emoji -> Báo lỗi Name")]
        public void Validate_NameWithEmoji()
        {
            var command = ValidCommand();
            command.Name = "Vé 🎟";

            var result = new CreateTicketTypeValidator().Validate(command);

            Assert.False(result.IsValid);
            Assert.Contains(result.Errors, error => error.PropertyName == "Name");
        }

        [Fact(DisplayName = "UTCID11 (A) - Tên chứa ký tự xuống dòng -> Báo lỗi Name")]
        public void Validate_NameWithNewline()
        {
            var command = ValidCommand();
            command.Name = "Vé\n";

            var result = new CreateTicketTypeValidator().Validate(command);

            Assert.False(result.IsValid);
            Assert.Contains(result.Errors, error => error.PropertyName == "Name");
        }

        [Fact(DisplayName = "UTCID12 (A) - Tên chứa tab -> Báo lỗi Name")]
        public void Validate_NameWithTab()
        {
            var command = ValidCommand();
            command.Name = "Vé\ttháng";

            var result = new CreateTicketTypeValidator().Validate(command);

            Assert.False(result.IsValid);
            Assert.Contains(result.Errors, error => error.PropertyName == "Name");
        }

        [Fact(DisplayName = "UTCID13 (B) - Tên rỗng -> Báo lỗi Name")]
        public void Validate_EmptyName()
        {
            var command = ValidCommand();
            command.Name = "";

            var result = new CreateTicketTypeValidator().Validate(command);

            Assert.False(result.IsValid);
            Assert.Contains(result.Errors, error => error.PropertyName == "Name");
        }

        [Fact(DisplayName = "UTCID14 (A) - Tên chỉ có khoảng trắng -> Báo lỗi Name")]
        public void Validate_WhitespaceName()
        {
            var command = ValidCommand();
            command.Name = "   ";

            var result = new CreateTicketTypeValidator().Validate(command);

            Assert.False(result.IsValid);
            Assert.Contains(result.Errors, error => error.PropertyName == "Name");
        }

        [Fact(DisplayName = "UTCID15 (A) - Tên null -> Báo lỗi Name")]
        public void Validate_NullName()
        {
            var command = ValidCommand();
            command.Name = null!;

            var result = new CreateTicketTypeValidator().Validate(command);

            Assert.False(result.IsValid);
            Assert.Contains(result.Errors, error => error.PropertyName == "Name");
        }

        [Fact(DisplayName = "UTCID16 (N) - Phân loại VE_THANG -> Hợp lệ")]
        public void Validate_MonthlyCategory()
        {
            var command = ValidCommand();
            command.TicketCategory = TicketCategoryEnum.VE_THANG;

            var result = new CreateTicketTypeValidator().Validate(command);

            Assert.True(result.IsValid);
        }

        [Fact(DisplayName = "UTCID17 (N) - Phân loại VE_LUOT -> Hợp lệ")]
        public void Validate_SingleUseCategory()
        {
            var command = ValidCommand();
            command.TicketCategory = TicketCategoryEnum.VE_LUOT;
            command.DurationDays = 1;

            var result = new CreateTicketTypeValidator().Validate(command);

            Assert.True(result.IsValid);
        }

        [Fact(DisplayName = "UTCID18 (A) - Phân loại không tồn tại -> Báo lỗi TicketCategory")]
        public void Validate_InvalidCategory()
        {
            var command = ValidCommand();
            command.TicketCategory = (TicketCategoryEnum)2;

            var result = new CreateTicketTypeValidator().Validate(command);

            Assert.False(result.IsValid);
            Assert.Contains(result.Errors, error => error.PropertyName == "TicketCategory");
        }

        [Fact(DisplayName = "UTCID19 (A) - Giá vé âm -> Báo lỗi Price")]
        public void Validate_NegativePrice()
        {
            var command = ValidCommand();
            command.Price = -50000;

            var result = new CreateTicketTypeValidator().Validate(command);

            Assert.False(result.IsValid);
            Assert.Contains(result.Errors, error => error.PropertyName == "Price");
        }

        [Fact(DisplayName = "UTCID20 (B) - Giá vé bằng 0 -> Báo lỗi Price")]
        public void Validate_ZeroPrice()
        {
            var command = ValidCommand();
            command.Price = 0;

            var result = new CreateTicketTypeValidator().Validate(command);

            Assert.False(result.IsValid);
            Assert.Contains(result.Errors, error => error.PropertyName == "Price");
        }

        [Fact(DisplayName = "UTCID21 (B) - Giá vé bằng 1 -> Hợp lệ")]
        public void Validate_MinimumPrice()
        {
            var command = ValidCommand();
            command.Price = 1;

            var result = new CreateTicketTypeValidator().Validate(command);

            Assert.True(result.IsValid);
        }

        [Fact(DisplayName = "UTCID22 (N) - Không gửi hiệu lực -> Hợp lệ và được tự xác định theo loại vé")]
        public void Validate_OmittedDuration()
        {
            var command = ValidCommand();
            command.DurationDays = null;

            var result = new CreateTicketTypeValidator().Validate(command);

            Assert.True(result.IsValid);
        }

        [Fact(DisplayName = "UTCID23 (B) - Hiệu lực 1 ngày -> Hợp lệ")]
        public void Validate_MinimumDuration()
        {
            var command = ValidCommand();
            command.TicketCategory = TicketCategoryEnum.VE_LUOT;
            command.DurationDays = 1;

            var result = new CreateTicketTypeValidator().Validate(command);

            Assert.True(result.IsValid);
        }

        [Fact(DisplayName = "UTCID24 (B) - Hiệu lực bằng 0 -> Báo lỗi DurationDays")]
        public void Validate_ZeroDuration()
        {
            var command = ValidCommand();
            command.DurationDays = 0;

            var result = new CreateTicketTypeValidator().Validate(command);

            Assert.False(result.IsValid);
            Assert.Contains(result.Errors, error => error.PropertyName == "DurationDays");
        }

        [Fact(DisplayName = "UTCID25 (A) - Hiệu lực âm -> Báo lỗi DurationDays")]
        public void Validate_NegativeDuration()
        {
            var command = ValidCommand();
            command.DurationDays = -1;

            var result = new CreateTicketTypeValidator().Validate(command);

            Assert.False(result.IsValid);
            Assert.Contains(result.Errors, error => error.PropertyName == "DurationDays");
        }

        [Fact(DisplayName = "UTCID26 (A) - Vé lượt gửi 30 ngày -> Báo lỗi DurationDays")]
        public void Validate_SingleUseWithMonthlyDuration_ReturnsError()
        {
            var command = ValidCommand();
            command.TicketCategory = TicketCategoryEnum.VE_LUOT;
            var result = new CreateTicketTypeValidator().Validate(command);
            Assert.Contains(result.Errors, error => error.PropertyName == "DurationDays");
        }

        [Fact(DisplayName = "UTCID27 (A) - Vé tháng gửi 1 ngày -> Báo lỗi DurationDays")]
        public void Validate_MonthlyWithSingleUseDuration_ReturnsError()
        {
            var command = ValidCommand();
            command.DurationDays = 1;
            var result = new CreateTicketTypeValidator().Validate(command);
            Assert.Contains(result.Errors, error => error.PropertyName == "DurationDays");
        }

        [Fact(DisplayName = "UTCID27B (B) - Vé lượt có TotalEntries > 60 -> Báo lỗi TotalEntries")]
        public void Validate_TotalEntriesAboveSixty_ShouldFail()
        {
            var command = ValidCommand();
            command.TicketCategory = TicketCategoryEnum.VE_LUOT;
            command.TotalEntries = 61;
            command.DurationDays = 90;
            var result = new CreateTicketTypeValidator().Validate(command);
            Assert.Contains(result.Errors, error => error.PropertyName == "TotalEntries");
        }

        [Theory(DisplayName = "UTCID28 (N) - Tạo vé -> Server tự đặt hiệu lực theo phân loại")]
        [InlineData(TicketCategoryEnum.VE_THANG, null, 30)]
        [InlineData(TicketCategoryEnum.VE_LUOT, null, 1)]
        [InlineData(TicketCategoryEnum.VE_THANG, 1, 30)]
        [InlineData(TicketCategoryEnum.VE_LUOT, 30, 1)]
        public async Task Handle_DerivesDurationFromCategory(TicketCategoryEnum category, int? suppliedDays, int expectedDays)
        {
            var ops = new Mock<ITicketTypeOperations>();
            TicketTypeEntity? saved = null;
            ops.Setup(r => r.AddAsync(It.IsAny<TicketTypeEntity>(), It.IsAny<CancellationToken>()))
                .Callback<TicketTypeEntity, CancellationToken>((entity, _) => saved = entity)
                .Returns(Task.CompletedTask);
            var command = ValidCommand();
            command.TicketCategory = category;
            command.DurationDays = suppliedDays;
            var result = await new CreateTicketTypeHandler(ops.Object, TicketTypeTestSupport.Mapper())
                .Handle(command, CancellationToken.None);
            Assert.Equal(expectedDays, saved!.DurationDays);
            Assert.Equal(expectedDays, result.DurationDays);
        }

        [Fact(DisplayName = "ValidateAsync - Tên loại vé bị trùng -> Báo lỗi Tên loại vé đã tồn tại")]
        public async Task ValidateAsync_DuplicateName_ShouldFail()
        {
            var ops = new Mock<ITicketTypeOperations>();
            ops.Setup(o => o.ExistsByNameAsync("Vé tháng VIP", null, It.IsAny<CancellationToken>()))
               .ReturnsAsync(true);

            var validator = new CreateTicketTypeValidator(ops.Object);
            var command = ValidCommand();

            var result = await validator.ValidateAsync(command);

            Assert.False(result.IsValid);
            Assert.Contains(result.Errors, e => e.PropertyName == "Name" && e.ErrorMessage.Contains("đã tồn tại"));
        }

        [Fact(DisplayName = "ValidateAsync - Tên loại vé chưa tồn tại -> Hợp lệ")]
        public async Task ValidateAsync_UniqueName_ShouldPass()
        {
            var ops = new Mock<ITicketTypeOperations>();
            ops.Setup(o => o.ExistsByNameAsync("Vé tháng VIP", null, It.IsAny<CancellationToken>()))
               .ReturnsAsync(false);

            var validator = new CreateTicketTypeValidator(ops.Object);
            var command = ValidCommand();

            var result = await validator.ValidateAsync(command);

            Assert.True(result.IsValid);
        }

        [Fact(DisplayName = "Handle - Có Validator và tên bị trùng -> Ném ValidationException")]
        public async Task Handle_WithValidator_DuplicateName_ThrowsValidationException()
        {
            var ops = new Mock<ITicketTypeOperations>();
            ops.Setup(o => o.ExistsByNameAsync("Vé tháng VIP", null, It.IsAny<CancellationToken>()))
               .ReturnsAsync(true);

            var validator = new CreateTicketTypeValidator(ops.Object);
            var handler = new CreateTicketTypeHandler(ops.Object, TicketTypeTestSupport.Mapper(), validator);

            var command = ValidCommand();

            await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
                handler.Handle(command, CancellationToken.None));
        }

        private static CreateTicketTypeCommand ValidCommand() => new()
        {
            Name = "Vé tháng VIP",
            TicketCategory = TicketCategoryEnum.VE_THANG,
            Price = 500000,
            DurationDays = 30
        };
    }
}

