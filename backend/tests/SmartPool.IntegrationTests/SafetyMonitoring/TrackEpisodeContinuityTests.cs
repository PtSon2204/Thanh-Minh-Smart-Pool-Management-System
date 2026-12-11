using Microsoft.EntityFrameworkCore;
using SmartPool.Infrastructure.Persistence.DbContext;

namespace SmartPool.IntegrationTests.SafetyMonitoring;

public sealed partial class SafetyMonitoringTests
{
    [Theory]
    [InlineData("MSA-AL-IT-033-01", .02)]
    [InlineData("MSA-AL-IT-033-02", .25)]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Integration")]
    public async Task NearbySwimmers_EachGetTheirOwnImageBackedAlert(string testCaseId, double offset)
    {
        _ = testCaseId;
        var first = Event();
        var second = first with
        {
            Decision = first.Decision with
            {
                TrackId = "2",
                Box = [.1 + offset, .1, .3 + offset, .5]
            }
        };
        await using var db = new SmartPoolDbContext(options);
        var one = await Repo(db).RecordAsync(first, default);
        var two = await Repo(db).RecordAsync(second, default);
        Assert.NotEqual(one.Alert.Id, two.Alert.Id);
        Assert.Equal(2, await db.Warnings.CountAsync());
        Assert.All(await db.Warnings.ToListAsync(), warning => Assert.False(string.IsNullOrEmpty(warning.ImageUrl)));
        Assert.Equal(2, events.Names.Count(name => name == "alert_created"));
    }

    [Fact(DisplayName = "MSA-AL-IT-034-01 | MovingPerson_PreservesPendingAlertBeyondCooldown_AndEscalatesSameRow")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "MSA-AL-IT-034-01")]
    public async Task MovingPerson_PreservesPendingAlertBeyondCooldown_AndEscalatesSameRow()
    {
        var command = Event();
        Guid id;
        await using (var db = new SmartPoolDbContext(options))
            id = (await Repo(db).RecordAsync(command, default)).Alert.Id;
        var later = command with
        {
            ObservedAt = command.ObservedAt.AddSeconds(30),
            Decision = command.Decision with
            {
                Box = [.7, .6, .9, .9]
            }
        };
        await using (var db = new SmartPoolDbContext(options))
            Assert.Equal(id, (await Repo(db).RecordAsync(later, default)).Alert.Id);
        await using (var db = new SmartPoolDbContext(options))
        {
            var critical = await Repo(db).RecordAsync(later with { Decision = later.Decision with { Severity = "CRITICAL" } }, default);
            Assert.Equal(id, critical.Alert.Id);
            Assert.Equal("CRITICAL", critical.Alert.Severity);
            Assert.Equal(1, await db.Warnings.CountAsync());
        }
    }

    [Fact(DisplayName = "MSA-AL-IT-035-01 | MovingAcknowledgedPerson_DoesNotReopenSameSeverityAlert")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-65")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "MSA-AL-IT-035-01")]
    public async Task MovingAcknowledgedPerson_DoesNotReopenSameSeverityAlert()
    {
        var command = Event("CRITICAL");
        Guid id;
        await using (var db = new SmartPoolDbContext(options))
        {
            id = (await Repo(db).RecordAsync(command, default)).Alert.Id;
            await Repo(db).HandleAsync(id, "ACKNOWLEDGED", userId, true, default);
        }

        await using var verify = new SmartPoolDbContext(options);
        var later = command with
        {
            ObservedAt = command.ObservedAt.AddSeconds(30),
            Decision = command.Decision with
            {
                Box = [.7, .6, .9, .9]
            }
        };
        var result = await Repo(verify).RecordAsync(later, default);
        Assert.Equal(id, result.Alert.Id);
        Assert.Equal("ACKNOWLEDGED", result.Alert.Status);
        Assert.Equal(1, await verify.Warnings.CountAsync());
    }
}
