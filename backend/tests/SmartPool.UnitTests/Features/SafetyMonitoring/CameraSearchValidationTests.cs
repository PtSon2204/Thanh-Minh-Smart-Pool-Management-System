using FluentValidation;
using Moq;
using SmartPool.Application.Interfaces.Services;
using SmartPool.Application.Features.ManageEquipments.Queries.GetCameraList;

namespace SmartPool.UnitTests.Features.SafetyMonitoring;

public sealed class CameraSearchValidationTests
{
    [Theory]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [InlineData("CAM-UT-033-05", " \t ", true)]
    [InlineData("CAM-UT-033-06", "Camera demo", true)]
    [InlineData("CAM-UT-033-07", "phía bên phải", true)]
    [InlineData("CAM-UT-033-08", "mét 7", true)]
    public void ValidateCameraSearch_AllowedNameOrLocation_AcceptsInput(string testCaseId, string search, bool valid)
    {
        _ = testCaseId;
        Assert.Equal(valid, new GetCameraListValidator().Validate(new GetCameraListQuery(Search: search)).IsValid);
    }

    [Theory]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [InlineData("CAM-UT-033-01", "t", false)]
    [InlineData("CAM-UT-033-02", " t ! ", false)]
    [InlineData("CAM-UT-033-03", "%_", false)]
    [InlineData("CAM-UT-033-04", "7", false)]
    public void ValidateCameraSearch_ShortOrPunctuationInput_RejectsInput(string testCaseId, string search, bool valid)
    {
        _ = testCaseId;
        Assert.Equal(valid, new GetCameraListValidator().Validate(new GetCameraListQuery(Search: search)).IsValid);
    }

    [Fact(DisplayName = "CAM-UT-034-01 | NormalizeCameraSearch_EmbeddedWhitespace_RemovesWhitespace")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "CAM-UT-034-01")]
    public void NormalizeCameraSearch_EmbeddedWhitespace_RemovesWhitespace()
    {
        Assert.Equal("camera2", GetCameraListValidator.NormalizeSearch(" ca\tmera \n2 "));
    }

    [Fact(DisplayName = "CAM-UT-035-01 | ValidateCameraSearch_NormalizedLengthAtLimit_AcceptsSearch")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "CAM-UT-035-01")]
    public void ValidateCameraSearch_NormalizedLengthAtLimit_AcceptsSearch()
    {
        var validator = new GetCameraListValidator();
        Assert.True(validator.Validate(new GetCameraListQuery(Search: string.Concat(Enumerable.Repeat("a ", 200)))).IsValid);
    }

    [Fact(DisplayName = "CAM-UT-036-01 | ValidateCameraSearch_LengthAboveLimit_RejectsSearch")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "CAM-UT-036-01")]
    public void ValidateCameraSearch_LengthAboveLimit_RejectsSearch()
    {
        var validator = new GetCameraListValidator();
        Assert.False(validator.Validate(new GetCameraListQuery(Search: new string ('a', 201))).IsValid);
    }

    [Theory]
    [InlineData("CAM-UT-037-01", null)]
    [InlineData("CAM-UT-037-02", "")]
    [InlineData("CAM-UT-037-03", " \t\n ")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    public void Search_OmittedOrBlankApiFilter_AllowsInitialListAndReset(string testCaseId, string? search)
    {
        _ = testCaseId;
        // The UI rejects an empty search submission. The optional API filter
        // remains empty for initial loading and the explicit Reset action.
        Assert.True(new GetCameraListValidator().Validate(new GetCameraListQuery(Search: search)).IsValid);
    }

    [Theory]
    [InlineData("CAM-UT-038-01", "t")]
    [InlineData("CAM-UT-038-02", " t ! ")]
    [InlineData("CAM-UT-038-03", "%_")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    public async Task Search_InvalidInput_DoesNotReadRepositoryOrCameraStatus(string testCaseId, string search)
    {
        _ = testCaseId;
        var repository = new Mock<ICameraListRepository>(MockBehavior.Strict);
        var cameras = new Mock<ICameraService>(MockBehavior.Strict);
        var handler = new GetCameraListHandler(repository.Object, cameras.Object, new GetCameraListValidator());
        await Assert.ThrowsAsync<ValidationException>(() => handler.Handle(new(Search: search), default));
        repository.VerifyNoOtherCalls();
        cameras.VerifyNoOtherCalls();
    }
}
