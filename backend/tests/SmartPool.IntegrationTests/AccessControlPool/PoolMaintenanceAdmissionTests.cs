using Microsoft.EntityFrameworkCore;
using SmartPool.Domain.Entities;

namespace SmartPool.IntegrationTests.AccessControlPool;

[CollectionDefinition("Pool access operational state", DisableParallelization = true)]
public sealed class PoolAccessOperationalStateCollection { }

[Collection("Pool access operational state")]
public sealed class PoolMaintenanceAdmissionTests
{
    private static readonly DateTimeOffset Instant = DateTimeOffset.Parse("2026-10-05T10:00:00Z");

    [Theory]
    [InlineData("monthly")]
    [InlineData("single")]
    [InlineData("multi")]
    public async Task MaintenanceDeniesEligibleTicketWithoutChangingIt(string category)
    {
        await using var fixture = await AdmissionFixture.CreateAsync();
        var id = fixture.TicketId;
        var code = fixture.QrCode;
        if (category != "monthly")
        {
            (id, code) = await fixture.AddSingleUseTicketWithLegacyBalanceAsync(5);
            if (category == "multi")
            {
                var typeId = await fixture.Context.Tickets.Where(t => t.Id == id).Select(t => t.TicketTypeId).SingleAsync();
                await fixture.Context.TicketTypes.Where(t => t.Id == typeId).ExecuteUpdateAsync(s => s.SetProperty(t => t.TotalEntries, 5));
            }
        }
        var config = await fixture.Context.PoolOperationalConfigs.AsNoTracking().FirstAsync();
        var before = await fixture.Context.Tickets.AsNoTracking().SingleAsync(t => t.Id == id);
        try
        {
            await SetStatus(fixture, config.Id, "Maintenance");
            var result = await fixture.CreateOperations(Instant).ConfirmAsync(code, "Qr", fixture.OperatorId, 2, default);
            Assert.False(result.Allowed);
            Assert.Equal("PoolMaintenance", result.Reason);
            Assert.Contains("bảo trì", result.Message);
            var after = await fixture.Context.Tickets.AsNoTracking().SingleAsync(t => t.Id == id);
            Assert.Equal(before.QrCode, after.QrCode);
            Assert.Equal(before.RemainingEntries, after.RemainingEntries);
            Assert.Equal(before.Status, after.Status);
            Assert.Equal(before.UpdatedAt, after.UpdatedAt);
            var log = Assert.Single(await fixture.ReadTicketLogsAsync(id));
            Assert.Equal("Denied", log.Status);
            Assert.Equal("PoolMaintenance", log.Message);
        }
        finally { await SetStatus(fixture, config.Id, config.OperationalStatus); }
    }

    [Fact]
    public async Task OperatingMaintenanceOperatingPreservesBalanceCodeAndSummaryOnDenial()
    {
        await using var fixture = await AdmissionFixture.CreateAsync();
        var (id, code) = await fixture.AddSingleUseTicketWithLegacyBalanceAsync(5);
        var typeId = await fixture.Context.Tickets.Where(t => t.Id == id).Select(t => t.TicketTypeId).SingleAsync();
        await fixture.Context.TicketTypes.Where(t => t.Id == typeId).ExecuteUpdateAsync(s => s.SetProperty(t => t.TotalEntries, 5));
        // The fixture sets legacy balances with raw SQL; admission must start with fresh persisted values.
        fixture.Context.ChangeTracker.Clear();
        var config = await fixture.Context.PoolOperationalConfigs.AsNoTracking().FirstAsync();
        var date = new DateOnly(2026, 10, 5);
        try
        {
            await SetStatus(fixture, config.Id, "Operating");
            var operations = fixture.CreateOperations(Instant);
            var initialSummary = await operations.GetDailySummaryAsync(date, default);
            Assert.True((await operations.ConfirmAsync(code, "Qr", fixture.OperatorId, default)).Allowed);
            var accepted = await fixture.Context.Tickets.AsNoTracking().SingleAsync(t => t.Id == id);
            Assert.Equal(4, accepted.RemainingEntries);
            Assert.NotEqual(code, accepted.QrCode);

            await SetStatus(fixture, config.Id, "Maintenance");
            var denied = await fixture.CreateOperations(Instant.AddSeconds(1)).ConfirmAsync(accepted.QrCode, "Manual", fixture.OperatorId, default);
            Assert.Equal("PoolMaintenance", denied.Reason);
            var afterDenial = await fixture.Context.Tickets.AsNoTracking().SingleAsync(t => t.Id == id);
            Assert.Equal(accepted.RemainingEntries, afterDenial.RemainingEntries);
            Assert.Equal(accepted.QrCode, afterDenial.QrCode);
            Assert.Equal(initialSummary.AcceptedEntries + 1, (await operations.GetDailySummaryAsync(date, default)).AcceptedEntries);

            await SetStatus(fixture, config.Id, "Operating");
            Assert.True((await fixture.CreateOperations(Instant.AddSeconds(2)).ConfirmAsync(accepted.QrCode, "Qr", fixture.OperatorId, default)).Allowed);
            Assert.Equal(3, await fixture.ReadRemainingEntriesAsync(id));
            Assert.Equal(initialSummary.AcceptedEntries + 2, (await operations.GetDailySummaryAsync(date, default)).AcceptedEntries);
            Assert.Equal(new[] { "Allowed", "Denied", "Allowed" }, (await fixture.ReadTicketLogsAsync(id)).Select(x => x.Status));
        }
        finally { await SetStatus(fixture, config.Id, config.OperationalStatus); }
    }

    [Fact]
    public async Task AdmissionWaitsForAnInFlightMaintenanceUpdateAndReadsItsCommittedStatus()
    {
        await using var fixture = await AdmissionFixture.CreateAsync();
        var config = await fixture.Context.PoolOperationalConfigs.AsNoTracking().FirstAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            await SetStatus(fixture, config.Id, "Operating");
            await using var writer = fixture.CreateContext();
            await using var transaction = await writer.Database.BeginTransactionAsync(timeout.Token);
            await writer.PoolOperationalConfigs.Where(c => c.Id == config.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.OperationalStatus, "Maintenance"), timeout.Token);
            await using var reader = fixture.CreateContext();
            await reader.Database.OpenConnectionAsync(timeout.Token);
            var readerPid = ((Npgsql.NpgsqlConnection)reader.Database.GetDbConnection()).ProcessID;
            var confirmation = fixture.CreateOperations(reader, Instant).ConfirmAsync(fixture.QrCode, "Qr", fixture.OperatorId, timeout.Token);
            var blocked = false;
            for (var attempt = 0; attempt < 40; attempt++)
            {
                blocked = await fixture.Context.Database.SqlQuery<bool>($"SELECT EXISTS (SELECT 1 FROM pg_stat_activity WHERE pid = {readerPid} AND wait_event_type = 'Lock') AS \"Value\"")
                    .SingleAsync(timeout.Token);
                if (blocked) break;
                await Task.Delay(50, timeout.Token);
            }
            Assert.True(blocked, "Admission must wait for the authoritative status row instead of reading a stale Operating value.");
            Assert.False(confirmation.IsCompleted);
            await transaction.CommitAsync(timeout.Token);
            var result = await confirmation;
            Assert.False(result.Allowed);
            Assert.Equal("PoolMaintenance", result.Reason);
            Assert.DoesNotContain(await fixture.ReadTicketLogsAsync(), log => log.Status == "Allowed");
        }
        finally { await SetStatus(fixture, config.Id, config.OperationalStatus); }
    }

    private static Task<int> SetStatus(AdmissionFixture fixture, Guid id, string status) =>
        fixture.Context.PoolOperationalConfigs.Where(c => c.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.OperationalStatus, status));
}
