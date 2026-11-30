using FluentValidation;
using Moq;
using SmartPool.Application.Features.ManageWaterQuality.Queries.PreviewWaterQualityEvaluation;
using SmartPool.Application.Features.ManageWaterQuality.Services;
using SmartPool.Application.Interfaces.Repositories;
using Xunit;

namespace SmartPool.UnitTests.Features.ManageWaterQuality;

public sealed class PreviewWaterQualityEvaluationTests
{
    private readonly IWaterQualityEvaluator _evaluator = new WaterQualityEvaluator();
    private readonly IValidator<PreviewWaterQualityEvaluationQuery> _validator = new PreviewWaterQualityEvaluationValidator();
    private readonly Mock<IWaterQualityOperations> _operationsMock = new();

    [Fact(DisplayName = "UTC_WQP01 (N) - Xem trước với chỉ số nước đạt chuẩn và không truyền repository -> Đánh giá WithinLimits")]
    public async Task UTC_WQP01_ValidInputWithoutOperations_ReturnsWithinLimits()
    {
        var handler = new PreviewWaterQualityEvaluationHandler(_evaluator, _validator, operations: null);

        var result = await handler.Handle(new PreviewWaterQualityEvaluationQuery
        {
            PhValue = 7.4m,
            FreeChlorineMgL = 1.8m,
            IsWaterClear = true
        }, CancellationToken.None);

        Assert.Equal(WaterQualityConstants.StatusWithinLimits, result.Status);
        Assert.False(result.ThreeDayTrendDetected);
    }

    [Fact(DisplayName = "UTC_WQP02 (N) - Xem trước khi phát hiện xu hướng xấu đi 3 ngày -> Gắn kèm cảnh báo xu hướng và hóa chất đề xuất")]
    public async Task UTC_WQP02_WhenThreeDayTrendIsDeteriorating_EnrichesResultWithTrendChemicals()
    {
        _operationsMock
            .Setup(o => o.EvaluateThreeDayTrendPreviewAsync(7.3m, 1.2m, true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new WaterQualityTrendAnalysisResult
            {
                IsDeteriorating = true,
                Summary = "Xu hướng 3 ngày: pH giảm liên tục 3 ngày.",
                Findings = ["pH giảm liên tục 3 ngày (7.70 → 7.50 → 7.30)"],
                SuggestedChemicals = ["Soda Ash (Na2CO3)"]
            });

        var handler = new PreviewWaterQualityEvaluationHandler(_evaluator, _validator, _operationsMock.Object);

        var result = await handler.Handle(new PreviewWaterQualityEvaluationQuery
        {
            PhValue = 7.3m,
            FreeChlorineMgL = 1.2m,
            IsWaterClear = true
        }, CancellationToken.None);

        Assert.Equal(WaterQualityConstants.StatusWithinLimits, result.Status);
        Assert.True(result.ThreeDayTrendDetected);
        Assert.Contains("pH giảm liên tục", result.ThreeDayTrendSummary);
        Assert.Contains("Soda Ash (Na2CO3)", result.TrendSuggestedChemicals);
    }

    [Fact(DisplayName = "UTC_WQP03 (N) - Xem trước khi chuỗi 3 ngày ổn định -> ThreeDayTrendDetected giữ nguyên false")]
    public async Task UTC_WQP03_WhenThreeDayTrendStable_LeavesTrendFalse()
    {
        _operationsMock
            .Setup(o => o.EvaluateThreeDayTrendPreviewAsync(7.4m, 2.0m, true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new WaterQualityTrendAnalysisResult { IsDeteriorating = false });

        var handler = new PreviewWaterQualityEvaluationHandler(_evaluator, _validator, _operationsMock.Object);

        var result = await handler.Handle(new PreviewWaterQualityEvaluationQuery
        {
            PhValue = 7.4m,
            FreeChlorineMgL = 2.0m,
            IsWaterClear = true
        }, CancellationToken.None);

        Assert.False(result.ThreeDayTrendDetected);
        Assert.Empty(result.TrendSuggestedChemicals);
    }

    [Theory(DisplayName = "UTC_WQP04 (E) - Xem trước với chỉ số pH hoặc Clo không hợp lệ -> Ném ValidationException")]
    [InlineData(-1.0, 1.5)]
    [InlineData(15.0, 1.5)]
    [InlineData(7.4, -0.5)]
    [InlineData(7.4, 25.0)]
    public async Task UTC_WQP04_InvalidPhOrChlorine_ThrowsValidationException(double ph, double chlorine)
    {
        var handler = new PreviewWaterQualityEvaluationHandler(_evaluator, _validator, _operationsMock.Object);

        await Assert.ThrowsAsync<ValidationException>(() => handler.Handle(new PreviewWaterQualityEvaluationQuery
        {
            PhValue = (decimal)ph,
            FreeChlorineMgL = (decimal)chlorine
        }, CancellationToken.None));
    }
}
