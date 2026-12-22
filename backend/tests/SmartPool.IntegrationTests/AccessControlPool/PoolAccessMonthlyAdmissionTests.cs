using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace SmartPool.IntegrationTests.AccessControlPool;

public sealed class PoolAccessMonthlyAdmissionTests
{
    [Fact]
    public async Task GivenFreshSingleUseTicketWithLegacyBalance_WhenConfirmingTwice_ThenItIsUsedOnceAndRemainingEntriesIsZero()
    {
        await using var fixture = await AdmissionFixture.CreateAsync();
        try
        {
            var ticket = await fixture.AddSingleUseTicketWithLegacyBalanceAsync(15);
            Assert.Equal(15, await fixture.ReadRemainingEntriesAsync(ticket.Id));
            var instant = DateTimeOffset.Parse("2026-10-05T10:00:00Z");
            var lookup = await fixture.CreateOperations(instant).LookupAsync(ticket.QrCode, CancellationToken.None);
            using var lookupJson = JsonDocument.Parse(JsonSerializer.Serialize(lookup));

            Assert.True(lookupJson.RootElement.GetProperty("Found").GetBoolean());
            Assert.True(lookupJson.RootElement.GetProperty("IsValid").GetBoolean());
            Assert.Equal("Allowed", lookupJson.RootElement.GetProperty("Reason").GetString());

            var first = await fixture.CreateOperations(instant).ConfirmAsync(
                ticket.QrCode, "Qr", fixture.OperatorId, CancellationToken.None);
            using var firstJson = JsonDocument.Parse(JsonSerializer.Serialize(first));
            var second = await fixture.CreateOperations(instant.AddSeconds(6)).ConfirmAsync(
                ticket.QrCode, "Qr", fixture.OperatorId, CancellationToken.None);
            using var secondJson = JsonDocument.Parse(JsonSerializer.Serialize(second));
            var logs = await fixture.ReadTicketLogsAsync(ticket.Id);

            Assert.True(firstJson.RootElement.GetProperty("Allowed").GetBoolean());
            Assert.Equal("Allowed", firstJson.RootElement.GetProperty("Reason").GetString());
            Assert.Equal("Used", firstJson.RootElement.GetProperty("Ticket").GetProperty("Status").GetString());
            Assert.False(secondJson.RootElement.GetProperty("Allowed").GetBoolean());
            Assert.Equal("TicketInactive", secondJson.RootElement.GetProperty("Reason").GetString());
            Assert.Equal("Vé không còn hiệu lực.", secondJson.RootElement.GetProperty("Message").GetString());
            Assert.Equal("Used", await fixture.Context.Tickets.AsNoTracking()
                .Where(item => item.Id == ticket.Id).Select(item => item.Status).SingleAsync());
            Assert.Equal(0, await fixture.ReadRemainingEntriesAsync(ticket.Id));
            Assert.Equal(new[] { "Allowed", "Denied" }, logs.Select(log => log.Status));
            Assert.Equal(new[] { "Allowed", "TicketInactive" }, logs.Select(log => log.Message));
        }
        finally
        {
            await fixture.CleanupAsync();
            Assert.Equal((2, 2, 2), fixture.CleanupCounts);
        }
    }

    [Fact]
    public async Task GivenFreshMonthlyTicket_WhenLookingUpBeforeEntry_ThenItRemainsEligibleWithoutWritingALog()
    {
        await using var fixture = await AdmissionFixture.CreateAsync();
        try
        {
            var operation = fixture.CreateOperations(DateTimeOffset.Parse("2026-10-05T10:00:00Z"));

            var response = await operation.LookupAsync(fixture.QrCode, CancellationToken.None);
            var json = JsonSerializer.Serialize(response);
            var observed = JsonDocument.Parse(json);

            Assert.True(observed.RootElement.GetProperty("Found").GetBoolean());
            Assert.True(observed.RootElement.GetProperty("IsValid").GetBoolean());
            Assert.Equal("Allowed", observed.RootElement.GetProperty("Reason").GetString());
            Assert.Equal(JsonValueKind.Null, observed.RootElement.GetProperty("Ticket").GetProperty("RemainingEntries").ValueKind);
            Assert.Equal(0, await fixture.Context.EntryLogs.CountAsync(log => log.TicketId == fixture.TicketId));
        }
        finally
        {
            await fixture.CleanupAsync();
        }
    }

    [Fact]
    public async Task GivenMalformedTicketCode_WhenLookingItUp_ThenItReturnsNotFoundWithoutWritingALog()
    {
        await using var fixture = await AdmissionFixture.CreateAsync();
        try
        {
            var response = await fixture.CreateOperations(DateTimeOffset.Parse("2026-10-05T10:00:00Z"))
                .LookupAsync("' OR 1=1 --", CancellationToken.None);
            using var observed = JsonDocument.Parse(JsonSerializer.Serialize(response));

            Assert.False(observed.RootElement.GetProperty("Found").GetBoolean());
            Assert.Equal("TicketNotFound", observed.RootElement.GetProperty("Reason").GetString());
            Assert.Empty(await fixture.ReadTicketLogsAsync());
        }
        finally
        {
            await fixture.CleanupAsync();
        }
    }

        [Theory]
        [InlineData("inactive_ticket", "TicketInactive")]
        [InlineData("expired", "TicketExpired")]
        [InlineData("unsupported_category", "UnsupportedCategory")]
    public async Task GivenIneligibleTicket_WhenLookingItUp_ThenTheEligibilityReasonIsReturnedWithoutWriting(string scenario, string reason)
    {
        await using var fixture = await AdmissionFixture.CreateAsync();
        try
        {
            switch (scenario)
            {
                case "inactive_ticket":
                    await fixture.Context.Tickets.Where(ticket => ticket.Id == fixture.TicketId)
                        .ExecuteUpdateAsync(setters => setters.SetProperty(ticket => ticket.Status, "Used"));
                    break;
                case "expired":
                    await fixture.Context.Tickets.Where(ticket => ticket.Id == fixture.TicketId)
                        .ExecuteUpdateAsync(setters => setters.SetProperty(ticket => ticket.ExpiryDate,
                            DateTime.SpecifyKind(new DateTime(2026, 10, 4), DateTimeKind.Utc)));
                    break;
                case "unsupported_category":
                    await fixture.Context.TicketTypes.Where(type => type.Id == fixture.TicketTypeId)
                        .ExecuteUpdateAsync(setters => setters.SetProperty(type => type.TicketCategory, "UNSUPPORTED"));
                    break;
            }

            var response = await fixture.CreateOperations(DateTimeOffset.Parse("2026-10-05T10:00:00Z"))
                .LookupAsync(fixture.QrCode, CancellationToken.None);

            Assert.False(response.IsValid);
            Assert.Equal(reason, response.Reason);
            Assert.Empty(await fixture.ReadTicketLogsAsync());
        }
        finally
        {
            await fixture.CleanupAsync();
        }
    }

    [Fact]
    public async Task GivenUnknownTicket_WhenConfirming_ThenItWritesOneDeniedLogWithoutATicketId()
    {
        await using var fixture = await AdmissionFixture.CreateAsync();
        // Use a dedicated timestamp so parallel/previous tests that emit TicketId=null logs cannot collide.
        var instant = DateTimeOffset.Parse("2026-10-05T10:12:34Z");
        try
        {
            var result = await fixture.CreateOperations(instant).ConfirmAsync(
                $"UNKNOWN_{Guid.NewGuid():N}", "Qr", fixture.OperatorId, CancellationToken.None);
            var log = await fixture.Context.EntryLogs.SingleAsync(entry => entry.TicketId == null
                && entry.OperatorId == fixture.OperatorId && entry.ScanTime == instant.UtcDateTime);

            Assert.False(result.Allowed);
            Assert.Equal("TicketNotFound", result.Reason);
            Assert.Equal("Denied", log.Status);
            Assert.Equal("TicketNotFound", log.Message);
        }
        finally
        {
            await fixture.Context.EntryLogs.Where(entry => entry.TicketId == null
                && entry.OperatorId == fixture.OperatorId && entry.ScanTime == instant.UtcDateTime).ExecuteDeleteAsync();
            await fixture.CleanupAsync();
        }
    }

    [Fact]
    public async Task GivenAcceptedEntry_WhenConfirmingAgainAfterFiveSeconds_ThenCodeRotatesOldCodeNotFoundAndNewCodeDeniedToday()
    {
        await using var fixture = await AdmissionFixture.CreateAsync();
        var firstTime = DateTimeOffset.Parse("2026-10-05T10:00:00Z");
        try
        {
            var first = await fixture.CreateOperations(firstTime).ConfirmAsync(
                fixture.QrCode, "Qr", fixture.OperatorId, CancellationToken.None);
            var rotatedCode = await fixture.Context.Tickets.AsNoTracking()
                .Where(ticket => ticket.Id == fixture.TicketId)
                .Select(ticket => ticket.QrCode)
                .SingleAsync();
            var oldCodeRetry = await fixture.CreateOperations(firstTime.AddSeconds(6)).ConfirmAsync(
                fixture.QrCode, "Qr", fixture.OperatorId, CancellationToken.None);
            var second = await fixture.CreateOperations(firstTime.AddSeconds(7)).ConfirmAsync(
                rotatedCode, "Qr", fixture.OperatorId, CancellationToken.None);
            var json = JsonSerializer.Serialize(second);
            using var observed = JsonDocument.Parse(json);
            var logs = await fixture.ReadTicketLogsAsync();

            Assert.True(first.Allowed);
            Assert.NotEqual(fixture.QrCode, rotatedCode);
            Assert.False(oldCodeRetry.Allowed);
            Assert.Equal("TicketNotFound", oldCodeRetry.Reason);
            Assert.False(observed.RootElement.GetProperty("Allowed").GetBoolean());
            Assert.Equal("AlreadyEnteredToday", observed.RootElement.GetProperty("Reason").GetString());
            Assert.Equal(firstTime.UtcDateTime, second.Ticket!.UsedAt);
            Assert.Equal(new[] { "Allowed", "Denied" }, logs.Select(log => log.Status));
        }
        finally
        {
            await fixture.Context.EntryLogs.Where(entry => entry.TicketId == null
                && entry.OperatorId == fixture.OperatorId && entry.ScanTime == firstTime.AddSeconds(6).UtcDateTime).ExecuteDeleteAsync();
            await fixture.CleanupAsync();
        }
    }

    [Theory]
    [InlineData("allowed")]
        public async Task GivenHistoricalAllowedLog_WhenLookingUpSameDay_ThenItIsInvalidWithoutWritingALog(string status)
    {
        await using var fixture = await AdmissionFixture.CreateAsync();
        try
        {
            await fixture.AddLogAsync(status, DateTime.SpecifyKind(new DateTime(2026, 10, 5, 9, 0, 0), DateTimeKind.Utc));

            var response = await fixture.CreateOperations(DateTimeOffset.Parse("2026-10-05T10:00:00Z"))
                .LookupAsync(fixture.QrCode, CancellationToken.None);
            using var observed = JsonDocument.Parse(JsonSerializer.Serialize(response));
            var logs = await fixture.ReadTicketLogsAsync();

            Assert.False(observed.RootElement.GetProperty("IsValid").GetBoolean());
            Assert.Equal("AlreadyEnteredToday", observed.RootElement.GetProperty("Reason").GetString());
            Assert.Single(logs);
            Assert.Equal(status, logs[0].Status);
        }
        finally
        {
            await fixture.CleanupAsync();
        }
    }

    [Fact]
    public async Task GivenYesterdayAcceptedAndDeniedEntries_WhenConfirmingToday_ThenTodayIsAllowed()
    {
        await using var fixture = await AdmissionFixture.CreateAsync();
        try
        {
            await fixture.AddLogAsync("Allowed", DateTime.SpecifyKind(new DateTime(2026, 10, 4, 17, 0, 0), DateTimeKind.Utc));
            var denied = await fixture.CreateOperations(DateTimeOffset.Parse("2026-10-04T18:00:00Z"))
                .ConfirmAsync(fixture.QrCode, "Qr", fixture.OperatorId, CancellationToken.None);
            var tomorrow = await fixture.CreateOperations(DateTimeOffset.Parse("2026-10-05T17:00:00Z"))
                .ConfirmAsync(fixture.QrCode, "Qr", fixture.OperatorId, CancellationToken.None);
            var logs = await fixture.ReadTicketLogsAsync();

            Assert.False(denied.Allowed);
            Assert.Equal("AlreadyEnteredToday", denied.Reason);
            Assert.True(tomorrow.Allowed);
            Assert.Equal(new[] { "Allowed", "Denied", "Allowed" }, logs.Select(log => log.Status));
        }
        finally
        {
            await fixture.CleanupAsync();
        }
    }

    [Fact]
    public async Task GivenAllowedLogAtVietnamMidnight_WhenCheckingAtMidnight_ThenCurrentVietnamDayIsConsumed()
    {
        await using var fixture = await AdmissionFixture.CreateAsync();
        try
        {
            await fixture.AddLogAsync("Allowed", DateTime.SpecifyKind(new DateTime(2026, 10, 4, 17, 0, 0), DateTimeKind.Utc));

            var response = await fixture.CreateOperations(DateTimeOffset.Parse("2026-10-04T17:00:00Z"))
                .LookupAsync(fixture.QrCode, CancellationToken.None);

            Assert.False(response.IsValid);
            Assert.Equal("AlreadyEnteredToday", response.Reason);
        }
        finally
        {
            await fixture.CleanupAsync();
        }
    }

    [Fact]
    public async Task GivenTwoConcurrentConfirmations_WhenTheyTargetOneFreshMonthlyTicket_ThenOnlyOneIsAllowed()
    {
        await using var fixture = await AdmissionFixture.CreateAsync();
        var instant = DateTimeOffset.Parse("2026-10-05T10:00:00Z");
        try
        {
            await using var firstContext = fixture.CreateContext();
            await using var secondContext = fixture.CreateContext();
            var firstOperation = fixture.CreateOperations(firstContext, instant);
            var secondOperation = fixture.CreateOperations(secondContext, instant);

            var results = await Task.WhenAll(
                firstOperation.ConfirmAsync(fixture.QrCode, "Qr", fixture.OperatorId, CancellationToken.None),
                secondOperation.ConfirmAsync(fixture.QrCode, "Qr", fixture.OperatorId, CancellationToken.None));
            var json = JsonSerializer.Serialize(results);
            using var observed = JsonDocument.Parse(json);
            var logs = await fixture.ReadTicketLogsAsync();

            Assert.Equal(1, results.Count(result => result.Allowed));
            Assert.Equal(1, results.Count(result => !result.Allowed && (result.Reason == "AlreadyEnteredToday" || result.Reason == "TicketNotFound")));
            Assert.Equal(1, logs.Count(log => log.Status == "Allowed"));
            Assert.Equal(2, observed.RootElement.GetArrayLength());
        }
        finally
        {
            await fixture.Context.EntryLogs.Where(entry => entry.TicketId == null
                && entry.OperatorId == fixture.OperatorId && entry.ScanTime == instant.UtcDateTime).ExecuteDeleteAsync();
            await fixture.CleanupAsync();
        }
    }

    [Fact]
    public async Task GivenReusedCodeAcrossUsedAndActiveTickets_WhenLookingUpAndConfirming_ThenActiveTicketIsResolved()
    {
        await using var fixture = await AdmissionFixture.CreateAsync();
        try
        {
            var (firstTicketId, _) = await fixture.AddSingleUseTicketWithLegacyBalanceAsync(1);
            var reusedCode = "123";
            await fixture.Context.Tickets.Where(t => t.Id == firstTicketId)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(t => t.QrCode, reusedCode)
                    .SetProperty(t => t.Status, "Used"));

            var (secondTicketId, _) = await fixture.AddSingleUseTicketWithLegacyBalanceAsync(1);
            await fixture.Context.Tickets.Where(t => t.Id == secondTicketId)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.QrCode, reusedCode));

            var instant = DateTimeOffset.Parse("2026-10-05T10:00:00Z");
            var operations = fixture.CreateOperations(instant);

            var lookup = await operations.LookupAsync(reusedCode, CancellationToken.None);
            Assert.True(lookup.Found);
            Assert.True(lookup.IsValid);
            Assert.Equal(secondTicketId, lookup.Ticket!.Id);

            var confirm = await operations.ConfirmAsync(reusedCode, "Manual", fixture.OperatorId, CancellationToken.None);
            Assert.True(confirm.Allowed);
            Assert.Equal(secondTicketId, confirm.Ticket!.Id);
            Assert.Equal("Used", confirm.Ticket.Status);
        }
        finally
        {
            await fixture.CleanupAsync();
        }
    }
}
