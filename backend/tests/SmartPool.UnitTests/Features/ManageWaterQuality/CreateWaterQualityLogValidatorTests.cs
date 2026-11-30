using SmartPool.Application.Features.ManageWaterQuality.Commands.CreateWaterQualityLog;
using Xunit;

namespace SmartPool.UnitTests.Features.ManageWaterQuality;

public sealed class CreateWaterQualityLogValidatorTests
{
    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private static readonly DateTime FixedNowUtc = new(2026, 11, 27, 8, 0, 0, DateTimeKind.Utc);

    private static CreateWaterQualityLogValidator CreateValidator() =>
        new(new FixedTimeProvider(new DateTimeOffset(FixedNowUtc, TimeSpan.Zero)));

    [Theory(DisplayName = "UTC_WQV01 (B) - Các giá trị biên hợp lệ của pH [0..14] và Clo [0..20] -> Đạt kiểm tra hợp lệ")]
    [InlineData(0.0, 0.0)]
    [InlineData(7.4, 1.8)]
    [InlineData(14.0, 20.0)]
    public async Task UTC_WQV01_BoundaryValidPhAndChlorine_PassesValidation(double ph, double chlorine)
    {
        var validator = CreateValidator();
        var command = new CreateWaterQualityLogCommand
        {
            InspectionTime = FixedNowUtc,
            PhValue = (decimal)ph,
            FreeChlorineMgL = (decimal)chlorine,
            Notes = new string('a', 500)
        };

        var result = await validator.ValidateAsync(command);

        Assert.True(result.IsValid);
    }

    [Theory(DisplayName = "UTC_WQV02 (B/A) - Chỉ số pH ngoài khoảng [0.00..14.00] -> Báo lỗi PhValue")]
    [InlineData(-0.01)]
    [InlineData(14.01)]
    public async Task UTC_WQV02_OutOfRangePh_FailsValidation(double invalidPh)
    {
        var validator = CreateValidator();
        var command = new CreateWaterQualityLogCommand
        {
            InspectionTime = FixedNowUtc,
            PhValue = (decimal)invalidPh,
            FreeChlorineMgL = 1.5m
        };

        var result = await validator.ValidateAsync(command);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.PropertyName == nameof(CreateWaterQualityLogCommand.PhValue));
    }

    [Theory(DisplayName = "UTC_WQV03 (B/A) - Chỉ số Clo tự do âm hoặc vượt ngưỡng 20 mg/L -> Báo lỗi FreeChlorineMgL")]
    [InlineData(-0.01)]
    [InlineData(20.01)]
    public async Task UTC_WQV03_OutOfRangeChlorine_FailsValidation(double invalidChlorine)
    {
        var validator = CreateValidator();
        var command = new CreateWaterQualityLogCommand
        {
            InspectionTime = FixedNowUtc,
            PhValue = 7.4m,
            FreeChlorineMgL = (decimal)invalidChlorine
        };

        var result = await validator.ValidateAsync(command);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.PropertyName == nameof(CreateWaterQualityLogCommand.FreeChlorineMgL));
    }

    [Fact(DisplayName = "UTC_WQV04 (B/A) - Thời gian đo vượt quá hiện tại hơn 5 phút -> Báo lỗi InspectionTime")]
    public async Task UTC_WQV04_FutureInspectionTimeBeyond5Minutes_FailsValidation()
    {
        var validator = CreateValidator();

        var withinGrace = await validator.ValidateAsync(new CreateWaterQualityLogCommand
        {
            InspectionTime = FixedNowUtc.AddMinutes(5),
            PhValue = 7.4m,
            FreeChlorineMgL = 1.5m
        });
        Assert.True(withinGrace.IsValid);

        var tooFarInFuture = await validator.ValidateAsync(new CreateWaterQualityLogCommand
        {
            InspectionTime = FixedNowUtc.AddMinutes(6),
            PhValue = 7.4m,
            FreeChlorineMgL = 1.5m
        });
        Assert.False(tooFarInFuture.IsValid);
        Assert.Contains(tooFarInFuture.Errors, e => e.PropertyName == nameof(CreateWaterQualityLogCommand.InspectionTime));
    }

    [Fact(DisplayName = "UTC_WQV05 (B/A) - Ghi chú vượt quá 500 ký tự -> Báo lỗi Notes")]
    public async Task UTC_WQV05_NotesExceeding500Chars_FailsValidation()
    {
        var validator = CreateValidator();
        var command = new CreateWaterQualityLogCommand
        {
            InspectionTime = FixedNowUtc,
            PhValue = 7.4m,
            FreeChlorineMgL = 1.5m,
            Notes = new string('x', 501)
        };

        var result = await validator.ValidateAsync(command);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.PropertyName == nameof(CreateWaterQualityLogCommand.Notes));
    }
}
