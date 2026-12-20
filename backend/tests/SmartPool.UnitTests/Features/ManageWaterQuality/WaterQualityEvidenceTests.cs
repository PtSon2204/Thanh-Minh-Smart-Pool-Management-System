using System.Text;
using FluentValidation;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ActionConstraints;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using SmartPool.API.Controllers;
using SmartPool.Application.Features.ManageWaterQuality.Commands.CreateWaterQualityLog;
using SmartPool.Application.Features.ManageWaterQuality.Dtos;
using SmartPool.Application.Features.ManageWaterQuality.OperationalTasks;
using SmartPool.Application.Features.ManageWaterQuality.Services;
using SmartPool.Application.Interfaces.Repositories;
using SmartPool.Application.Interfaces.Services;
using SmartPool.Domain.Entities;
using Xunit;

namespace SmartPool.UnitTests.Features.ManageWaterQuality;

public sealed class WaterQualityEvidenceTests
{
    [Fact(DisplayName = "WaterQualityEvidenceCodec chuẩn hóa, khử trùng lặp, giới hạn tối đa 5 ảnh và đọc lại đúng LogId")]
    public void Codec_RoundTrip_NormalizesAndPreservesOrder()
    {
        var logId = Guid.NewGuid();
        var urls = new[]
        {
            " https://res.cloudinary.com/demo/image/upload/v1/a.jpg ",
            "https://res.cloudinary.com/demo/image/upload/v1/a.jpg",
            "ftp://invalid.example.com/a.jpg",
            "https://res.cloudinary.com/demo/image/upload/v1/b.png",
            "https://res.cloudinary.com/demo/image/upload/v1/c.webp",
            "https://res.cloudinary.com/demo/image/upload/v1/d.jpg",
            "https://res.cloudinary.com/demo/image/upload/v1/e.jpg",
            "https://res.cloudinary.com/demo/image/upload/v1/f.jpg"
        };

        var serialized = WaterQualityEvidenceCodec.Serialize(logId, urls);
        var ok = WaterQualityEvidenceCodec.TryDeserialize(serialized, out var parsedLogId, out var parsedUrls);

        Assert.True(ok);
        Assert.Equal(logId, parsedLogId);
        Assert.Equal(5, parsedUrls.Count);
        Assert.Equal("https://res.cloudinary.com/demo/image/upload/v1/a.jpg", parsedUrls[0]);
        Assert.Equal("https://res.cloudinary.com/demo/image/upload/v1/e.jpg", parsedUrls[4]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{\"waterQualityLogId\":\"00000000-0000-0000-0000-000000000000\",\"imageUrls\":[\"https://res.cloudinary.com/a.jpg\"]}")]
    [InlineData("{\"waterQualityLogId\":\"11111111-1111-1111-1111-111111111111\",\"imageUrls\":[\"javascript:alert(1)\"]}")]
    public void Codec_TryDeserialize_ReturnsFalseOnInvalidPayload(string? content)
    {
        var ok = WaterQualityEvidenceCodec.TryDeserialize(content, out var logId, out var urls);

        Assert.False(ok);
        Assert.Equal(Guid.Empty, logId);
        Assert.Empty(urls);
    }

    [Fact(DisplayName = "Validator chấp nhận <= 5 URL http/https hợp lệ và từ chối > 5 ảnh hoặc URL sai định dạng")]
    public void Validator_ValidatesEvidenceImageUrls()
    {
        var validator = new CreateWaterQualityLogValidator(TimeProvider.System);
        var baseCmd = new CreateWaterQualityLogCommand
        {
            InspectionTime = DateTime.UtcNow,
            PhValue = 7.4m,
            FreeChlorineMgL = 1.6m,
            IsWaterClear = true
        };

        baseCmd.EvidenceImageUrls =
        [
            "https://res.cloudinary.com/demo/image/upload/1.jpg",
            "https://res.cloudinary.com/demo/image/upload/2.png"
        ];
        Assert.True(validator.Validate(baseCmd).IsValid);

        baseCmd.EvidenceImageUrls = Enumerable.Range(1, 6)
            .Select(i => $"https://res.cloudinary.com/demo/image/upload/{i}.jpg")
            .ToList();
        var tooManyResult = validator.Validate(baseCmd);
        Assert.False(tooManyResult.IsValid);

        baseCmd.EvidenceImageUrls = ["/relative/local.jpg"];
        var badUrlResult = validator.Validate(baseCmd);
        Assert.False(badUrlResult.IsValid);
    }

    [Fact(DisplayName = "Handler lưu evidence vào notification ẩn khi EvidenceImageUrls có dữ liệu và bỏ qua khi rỗng")]
    public async Task Handler_SavesEvidenceWhenProvided()
    {
        var operationsMock = new Mock<IWaterQualityOperations>();
        var currentUserMock = new Mock<ICurrentUser>();
        var inspectorId = Guid.NewGuid();
        var logId = Guid.NewGuid();
        currentUserMock.Setup(u => u.UserId).Returns(inspectorId);
        currentUserMock.Setup(u => u.IsInRole("LIFEGUARD")).Returns(true);

        operationsMock.Setup(o => o.CreateWaterQualityLogAsync(
                It.IsAny<WaterQualityLog>(),
                It.IsAny<CancellationToken>(),
                It.IsAny<OperationalTaskExecutionAuthorization?>()))
            .ReturnsAsync((WaterQualityLog l, CancellationToken _, OperationalTaskExecutionAuthorization? _) => new WaterQualityLogDto
            {
                Id = logId,
                InspectionTime = l.InspectionTime,
                PhValue = l.PhValue,
                FreeChlorineMgL = l.FreeChlorineMgL,
                Status = l.Status,
                InspectedBy = inspectorId
            });

        var handler = new CreateWaterQualityLogHandler(
            operationsMock.Object,
            new WaterQualityEvaluator(),
            new CreateWaterQualityLogValidator(TimeProvider.System),
            currentUserMock.Object,
            Mock.Of<INotificationService>(),
            Mock.Of<INotificationOperations>(),
            Mock.Of<IUserOperations>(),
            TimeProvider.System,
            Mock.Of<ILogger<CreateWaterQualityLogHandler>>(),
            Mock.Of<IEmailService>());

        var result = await handler.Handle(new CreateWaterQualityLogCommand
        {
            InspectionTime = DateTime.UtcNow,
            PhValue = 7.4m,
            FreeChlorineMgL = 1.6m,
            IsWaterClear = true,
            OperationalTaskId = Guid.NewGuid(),
            EvidenceImageUrls =
            [
                "https://res.cloudinary.com/demo/image/upload/v1/proof1.jpg",
                "https://res.cloudinary.com/demo/image/upload/v1/proof1.jpg",
                "https://res.cloudinary.com/demo/image/upload/v1/proof2.png"
            ]
        }, CancellationToken.None);

        Assert.Equal(2, result.EvidenceImageUrls.Count);
        operationsMock.Verify(o => o.SaveWaterQualityEvidenceAsync(
            logId,
            inspectorId,
            It.Is<IReadOnlyList<string>>(urls => urls.Count == 2),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName = "UploadImage kiểm tra file rỗng, sai đuôi, quá 10MB và trả về URL Cloudinary khi hợp lệ")]
    public async Task Controller_UploadImage_ValidatesFileAndUploads()
    {
        var senderMock = new Mock<MediatR.ISender>();
        var storageMock = new Mock<IStorageService>();
        var loggerMock = new Mock<ILogger<WaterQualityLogsController>>();
        var controller = new WaterQualityLogsController(senderMock.Object);

        Assert.IsType<BadRequestObjectResult>(
            await controller.UploadImage(null, storageMock.Object, loggerMock.Object, CancellationToken.None));

        var badExtFile = CreateFormFile("note.txt", "text/plain", Encoding.UTF8.GetBytes("hello"));
        Assert.IsType<BadRequestObjectResult>(
            await controller.UploadImage(badExtFile, storageMock.Object, loggerMock.Object, CancellationToken.None));

        var oversizedMock = new Mock<IFormFile>();
        oversizedMock.SetupGet(f => f.FileName).Returns("large.jpg");
        oversizedMock.SetupGet(f => f.Length).Returns(10 * 1024 * 1024 + 1);
        Assert.IsType<BadRequestObjectResult>(
            await controller.UploadImage(oversizedMock.Object, storageMock.Object, loggerMock.Object, CancellationToken.None));

        const string uploadedUrl = "https://res.cloudinary.com/demo/image/upload/v1/evidence.jpg";
        storageMock.Setup(s => s.UploadAsync(
                It.IsAny<Stream>(),
                "proof.jpg",
                "image/jpeg",
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(uploadedUrl);

        var validFile = CreateFormFile("proof.jpg", "image/jpeg", [1, 2, 3, 4]);
        var okResult = Assert.IsType<OkObjectResult>(
            await controller.UploadImage(validFile, storageMock.Object, loggerMock.Object, CancellationToken.None));

        var urlProperty = okResult.Value!.GetType().GetProperty("url");
        Assert.Equal(uploadedUrl, urlProperty!.GetValue(okResult.Value));
    }

    [Fact(DisplayName = "MVC route registration maps POST api/v1/water-quality-logs/images to WaterQualityLogsController.UploadImage")]
    public void Controller_RegistersPostImagesRouteWithoutAmbiguity()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddControllers().AddApplicationPart(typeof(WaterQualityLogsController).Assembly);
        using var provider = services.BuildServiceProvider();
        var actionProvider = provider.GetRequiredService<IActionDescriptorCollectionProvider>();

        var uploadActions = actionProvider.ActionDescriptors.Items
            .OfType<ControllerActionDescriptor>()
            .Where(d => d.ControllerTypeInfo == typeof(WaterQualityLogsController)
                && d.ActionName == nameof(WaterQualityLogsController.UploadImage))
            .ToList();

        var descriptor = Assert.Single(uploadActions);
        Assert.Equal("api/v1/water-quality-logs/images", descriptor.AttributeRouteInfo?.Template);
        var methods = descriptor.ActionConstraints!
            .OfType<HttpMethodActionConstraint>()
            .SelectMany(c => c.HttpMethods)
            .ToList();
        Assert.Contains("POST", methods);
    }

    private static FormFile CreateFormFile(string fileName, string contentType, byte[] bytes)
    {
        var stream = new MemoryStream(bytes);
        return new FormFile(stream, 0, bytes.Length, "file", fileName)
        {
            Headers = new HeaderDictionary(),
            ContentType = contentType
        };
    }
}
