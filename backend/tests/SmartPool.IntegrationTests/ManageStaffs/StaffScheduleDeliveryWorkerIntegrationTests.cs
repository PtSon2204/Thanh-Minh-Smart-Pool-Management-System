using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SmartPool.Application.Features.ManageStaffs.WorkPatterns;
using SmartPool.Application.Interfaces.Services;
using SmartPool.Domain.Entities;
using SmartPool.Infrastructure.Persistence.DbContext;
using SmartPool.Infrastructure.Persistence.Repositories.Staff;
using SmartPool.Application.Features.ManageStaffs.Onboarding;
using SmartPool.Infrastructure.StaffOnboarding;

namespace SmartPool.IntegrationTests.ManageStaffs;

public sealed class StaffScheduleDeliveryWorkerIntegrationTests
{
    [Fact]
    public async Task Initial_contract_uses_compact_pattern_and_later_change_keeps_day_list()
    {
        await using var fixture = await StaffWorkPatternTestFixture.CreateAsync();
        var contract = new ContractTerms("FULL_TIME", fixture.Today, fixture.Today.AddDays(180),
            Enumerable.Range(1, 7).Select(day => new WeeklyPatternDay(day,
                day is >= 1 and <= 5 ? [fixture.MorningShiftId] : [fixture.AfternoonShiftId])).ToList());
        var shifts = new Dictionary<Guid, Shift>
        {
            [fixture.MorningShiftId] = await fixture.Context.Shifts.SingleAsync(item => item.Id == fixture.MorningShiftId),
            [fixture.AfternoonShiftId] = await fixture.Context.Shifts.SingleAsync(item => item.Id == fixture.AfternoonShiftId)
        };
        var initialHtml = StaffOperations.BuildScheduleEmailContent(shifts, contract, "Synthetic ignored", "https://example.test/admin/staff/schedule");
        Assert.Contains("Thời hạn hợp đồng:", initialHtml);
        Assert.Contains("<table", initialHtml);
        Assert.Contains("Thứ Hai", initialHtml);
        Assert.Contains("Chủ Nhật", initialHtml);
        Assert.Contains("<table", initialHtml);
        Assert.DoesNotContain("Sáng", initialHtml);
        Assert.DoesNotContain("Synthetic ignored", initialHtml);
        var changeHtml = StaffOperations.BuildScheduleEmailContent(shifts, null, "Change <summary>", "https://example.test/admin/staff/schedule");
        Assert.Contains("&lt;summary&gt;", changeHtml);
        Assert.DoesNotContain("Change <summary>", changeHtml);
    }

    [Fact]
    public async Task ExpiredLeaseCannotBeOverwrittenByTheOriginalSendingWorker()
    {
        await using var fixture = await StaffWorkPatternTestFixture.CreateAsync();
        var now = fixture.Clock.GetUtcNow().UtcDateTime;
        var operationId = Guid.NewGuid();
        var oldestBatchTimestamp = new DateTime(1800, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var deliveries = new[]
        {
            (Id: Guid.NewGuid(), RecipientId: fixture.EmployeeId, CreatedAtUtc: oldestBatchTimestamp),
            (Id: Guid.NewGuid(), RecipientId: fixture.AdminId, CreatedAtUtc: oldestBatchTimestamp.AddSeconds(1))
        };
        var firstDeliveryId = deliveries[0].Id;
        var secondDeliveryId = deliveries[1].Id;
        foreach (var delivery in deliveries)
            fixture.Context.StaffScheduleDeliveries.Add(new StaffScheduleDelivery
            {
                Id = delivery.Id,
                OperationId = operationId,
                EmployeeId = fixture.EmployeeId,
                RecipientId = delivery.RecipientId,
                Channel = "EMAIL",
                RecipientEmail = $"{delivery.Id:N}@example.test",
                Subject = "Synthetic delivery",
                HtmlBody = "Synthetic body",
                Status = "Pending",
                AttemptCount = 0,
                CreatedAtUtc = delivery.CreatedAtUtc
            });
        await fixture.Context.SaveChangesAsync();

        var options = await IntegrationTestDatabase.CreateOptionsAsync();
        var mail = new LeasedEmailService(options, firstDeliveryId, secondDeliveryId, fixture.Clock.GetUtcNow().AddMinutes(3).UtcDateTime);
        var logger = new CapturingLogger();
        var services = new ServiceCollection()
            .AddLogging()
            .AddScoped(_ => new SmartPoolDbContext(options))
            .AddSingleton<IEmailService>(mail)
            .BuildServiceProvider();
        using var worker = new StaffScheduleDeliveryWorker(services.GetRequiredService<IServiceScopeFactory>(),
            fixture.Clock, logger);

        try
        {
            await worker.StartAsync(CancellationToken.None);
            await WaitForSignalOrWorkerFailureAsync(mail.FirstSendStarted.Task, logger, "first email send");
            var first = await fixture.Context.StaffScheduleDeliveries.AsNoTracking().SingleAsync(item => item.Id == firstDeliveryId);
            Assert.Equal("Unknown", first.Status);
            Assert.Equal("DELIVERY_RESULT_UNKNOWN", first.LastErrorCode);

            mail.ReleaseFirstSend.TrySetResult(true);
            await WaitForSignalOrWorkerFailureAsync(mail.SecondSendStarted.Task, logger, "second email send");

            var finalFirst = await fixture.Context.StaffScheduleDeliveries.AsNoTracking().SingleAsync(item => item.Id == firstDeliveryId);
            Assert.Equal("Unknown", finalFirst.Status);
            Assert.Equal("DELIVERY_RESULT_UNKNOWN", finalFirst.LastErrorCode);
        }
        finally
        {
            mail.ReleaseFirstSend.TrySetResult(true);
            using var shutdownTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try
            {
                await worker.StopAsync(shutdownTimeout.Token);
            }
            finally
            {
                await fixture.Context.StaffScheduleDeliveries.Where(item => item.OperationId == operationId).ExecuteDeleteAsync();
                await services.DisposeAsync();
            }
        }
    }

    private static async Task WaitForSignalOrWorkerFailureAsync(Task signal, CapturingLogger logger, string expectedAction)
    {
        var completed = await Task.WhenAny(signal, logger.BatchFailure.Task).WaitAsync(TimeSpan.FromSeconds(10));
        if (!ReferenceEquals(signal, completed))
        {
            var failure = await logger.BatchFailure.Task;
            Assert.True(false, $"The schedule delivery worker failed before the {expectedAction}: {failure}");
        }
        await signal;
    }

    private sealed class CapturingLogger : ILogger<StaffScheduleDeliveryWorker>
    {
        public TaskCompletionSource<Exception> BatchFailure { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (exception is not null) BatchFailure.TrySetResult(exception);
        }
    }

    private sealed class LeasedEmailService(DbContextOptions<SmartPoolDbContext> options, Guid firstDeliveryId,
        Guid secondDeliveryId, DateTime expiredAtUtc) : IEmailService
    {
        private readonly string firstDeliveryEmail = $"{firstDeliveryId:N}@example.test";
        private readonly string secondDeliveryEmail = $"{secondDeliveryId:N}@example.test";
        public TaskCompletionSource<bool> FirstSendStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> ReleaseFirstSend { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> SecondSendStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task SendAsync(string to, string subject, string htmlBody, CancellationToken cancellationToken = default)
        {
            if (string.Equals(to, firstDeliveryEmail, StringComparison.OrdinalIgnoreCase))
            {
                await using var context = new SmartPoolDbContext(options);
                await context.StaffScheduleDeliveries.Where(item => item.Id == firstDeliveryId && item.Status == "Sending" &&
                    item.LeaseUntilUtc <= expiredAtUtc)
                    .ExecuteUpdateAsync(update => update.SetProperty(item => item.Status, "Unknown")
                        .SetProperty(item => item.LastErrorCode, "DELIVERY_RESULT_UNKNOWN")
                        .SetProperty(item => item.LeaseId, (Guid?)null)
                        .SetProperty(item => item.LeaseUntilUtc, (DateTime?)null), cancellationToken);
                FirstSendStarted.TrySetResult(true);
                await ReleaseFirstSend.Task.WaitAsync(cancellationToken);
                return;
            }

            if (string.Equals(to, secondDeliveryEmail, StringComparison.OrdinalIgnoreCase))
            {
                SecondSendStarted.TrySetResult(true);
            }
        }

        public Task SendAsync(IEnumerable<string> recipients, string subject, string htmlBody,
            CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
