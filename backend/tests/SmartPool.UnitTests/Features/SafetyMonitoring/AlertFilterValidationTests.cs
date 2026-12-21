using Moq;
using SmartPool.Application.Features.SafetyMonitoring;
using SmartPool.Application.Interfaces.Services;

namespace SmartPool.UnitTests.Features.SafetyMonitoring;

public sealed class AlertFilterValidationTests
{
    [Theory]
    [InlineData("MSA-AL-UT-001-01", "time")]
    [InlineData("MSA-AL-UT-001-02", "severity")]
    [InlineData("MSA-AL-UT-001-03", "area")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    public async Task GetAlerts_InvalidFilter_RejectsBeforeReadingAlerts(string testCaseId, string invalidField)
    {
        _ = testCaseId;
        var service = new Mock<ISafetyMonitoringService>(MockBehavior.Strict);
        var handler = new GetAlertsHandler(service.Object, Mock.Of<ICurrentUser>());
        var now = DateTimeOffset.UtcNow;
        var query = invalidField switch
        {
            "time" => new GetAlertsQuery(FromTime: now, ToTime: now.AddSeconds(-1)),
            "severity" => new GetAlertsQuery(Severity: "NORMAL"),
            _ => new GetAlertsQuery(Area: new string ('a', 201))};
        await Assert.ThrowsAsync<ArgumentException>(() => handler.Handle(query, default));
        service.VerifyNoOtherCalls();
    }
}
