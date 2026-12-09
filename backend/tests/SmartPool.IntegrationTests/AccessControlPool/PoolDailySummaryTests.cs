namespace SmartPool.IntegrationTests.AccessControlPool;

[Collection("Pool access operational state")]
public sealed class PoolDailySummaryTests
{
    [Fact]
    public async Task SummaryCountsOnlyAllowedLogsWithinTheSelectedVietnamCalendarDay()
    {
        await using var fixture = await AdmissionFixture.CreateAsync();
        var operations = fixture.CreateOperations(DateTimeOffset.Parse("2026-10-05T10:00:00Z"));
        var date = new DateOnly(2026, 10, 5);
        var before = await operations.GetDailySummaryAsync(date, default);
        await fixture.AddLogAsync("Allowed", DateTimeOffset.Parse("2026-10-04T16:59:59Z").UtcDateTime);
        await fixture.AddLogAsync("Allowed", DateTimeOffset.Parse("2026-10-04T17:00:00Z").UtcDateTime);
        await fixture.AddLogAsync("allowed", DateTimeOffset.Parse("2026-10-05T16:59:59Z").UtcDateTime);
        await fixture.AddLogAsync("Denied", DateTimeOffset.Parse("2026-10-05T10:00:00Z").UtcDateTime);
        await fixture.AddLogAsync("Allowed", DateTimeOffset.Parse("2026-10-05T17:00:00Z").UtcDateTime);
        var summary = await operations.GetDailySummaryAsync(date, default);
        Assert.Equal(date, summary.Date);
        Assert.Equal(before.AcceptedEntries + 2, summary.AcceptedEntries);
        Assert.Equal(0, (await operations.GetDailySummaryAsync(new DateOnly(1901, 1, 1), default)).AcceptedEntries);
    }
}
