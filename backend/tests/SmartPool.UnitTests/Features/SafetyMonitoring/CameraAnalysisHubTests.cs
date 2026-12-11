using System.Security.Claims;
using Microsoft.AspNetCore.SignalR;
using Moq;
using SmartPool.Infrastructure.Services;

namespace SmartPool.UnitTests.Features.SafetyMonitoring;

public sealed class CameraAnalysisHubTests
{
    private static (NotificationHubBase Hub, Mock<IGroupManager> Groups) Create(string? role)
    {
        var user = new ClaimsPrincipal(new ClaimsIdentity(role is null ? [] : [new Claim(ClaimTypes.Role, role)], "test"));
        var context = new Mock<HubCallerContext>();
        context.SetupGet(x => x.User).Returns(user);
        context.SetupGet(x => x.ConnectionId).Returns("viewer-1");
        var groups = new Mock<IGroupManager>();
        groups.Setup(x => x.AddToGroupAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        return (new NotificationHubBase { Context = context.Object, Groups = groups.Object }, groups);
    }

    [Fact(DisplayName = "RT-UT-006-01 | SubscribeCamera_WithoutRole_RejectsWithoutJoiningGroup")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "RT-UT-006-01")]
    public async Task SubscribeCamera_WithoutRole_RejectsWithoutJoiningGroup()
    {
        var(hub, groups) = Create(null);
        await Assert.ThrowsAsync<HubException>(() => hub.SubscribeCameraAnalysis(Guid.NewGuid()));
        groups.Verify(x => x.AddToGroupAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName = "RT-UT-007-01 | SubscribeCamera_SalesRole_RejectsWithoutJoiningGroup")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "RT-UT-007-01")]
    public async Task SubscribeCamera_SalesRole_RejectsWithoutJoiningGroup()
    {
        var(hub, groups) = Create("SALES");
        await Assert.ThrowsAsync<HubException>(() => hub.SubscribeCameraAnalysis(Guid.NewGuid()));
        groups.Verify(x => x.AddToGroupAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData("RT-UT-008-01", "ADMIN")]
    [InlineData("RT-UT-008-02", "LIFEGUARD")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    public async Task SubscribeCamera_AllowedRole_JoinsRequestedGroup(string testCaseId, string role)
    {
        _ = testCaseId;
        var(hub, groups) = Create(role);
        var id = Guid.NewGuid();
        await hub.SubscribeCameraAnalysis(id);
        groups.Verify(x => x.AddToGroupAsync("viewer-1", $"camera-analysis_{id:N}", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("RT-UT-009-01", "ADMIN")]
    [InlineData("RT-UT-009-02", "LIFEGUARD")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    public async Task SubscribeCamera_EmptyCameraId_RejectsWithoutJoiningGroup(string testCaseId, string role)
    {
        _ = testCaseId;
        var(hub, groups) = Create(role);
        await Assert.ThrowsAsync<HubException>(() => hub.SubscribeCameraAnalysis(Guid.Empty));
        groups.Verify(x => x.AddToGroupAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
