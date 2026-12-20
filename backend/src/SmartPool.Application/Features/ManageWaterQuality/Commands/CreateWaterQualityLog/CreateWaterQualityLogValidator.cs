using FluentValidation;
using SmartPool.Application.Features.ManageWaterQuality.Services;

namespace SmartPool.Application.Features.ManageWaterQuality.Commands.CreateWaterQualityLog;

public sealed class CreateWaterQualityLogValidator : AbstractValidator<CreateWaterQualityLogCommand>
{
    public CreateWaterQualityLogValidator(TimeProvider timeProvider)
    {
        RuleFor(x => x.PhValue)
            .InclusiveBetween(0m, 14m)
            .WithMessage("Chỉ số pH phải nằm trong khoảng từ 0.00 đến 14.00.");

        RuleFor(x => x.FreeChlorineMgL)
            .GreaterThanOrEqualTo(0m)
            .WithMessage("Chỉ số Clo tự do không được âm.")
            .LessThanOrEqualTo(20m)
            .WithMessage("Chỉ số Clo tự do vượt quá ngưỡng tối đa cho phép đo (20 mg/L).");

        RuleFor(x => x.InspectionTime)
            .Must(time => time <= timeProvider.GetUtcNow().UtcDateTime.AddMinutes(5))
            .WithMessage("Thời gian đo không được vượt quá thời điểm hiện tại.");

        RuleFor(x => x.Notes)
            .MaximumLength(500)
            .WithMessage("Ghi chú không được vượt quá 500 ký tự.");

        RuleFor(x => x.EvidenceImageUrls)
            .Must(urls => urls is null || urls.Count <= WaterQualityEvidenceCodec.MaxEvidenceImages)
            .WithMessage($"Tối đa {WaterQualityEvidenceCodec.MaxEvidenceImages} ảnh chứng minh.");

        RuleForEach(x => x.EvidenceImageUrls)
            .Must(WaterQualityEvidenceCodec.IsValidHttpUrl)
            .WithMessage("Đường dẫn ảnh chứng minh không hợp lệ.")
            .When(x => x.EvidenceImageUrls is { Count: > 0 });
    }
}
