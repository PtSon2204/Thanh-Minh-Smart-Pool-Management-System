using Microsoft.EntityFrameworkCore;
using SmartPool.Domain.Entities;
using SmartPool.Infrastructure.Persistence.Repositories.WaterQuality;
using SmartPool.IntegrationTests.ManageStaffs;

namespace SmartPool.IntegrationTests;

public sealed class WaterQualityCleaningDeduplicationTests
{
    [Theory]
    [InlineData("Scheduled", 0, 0)]
    [InlineData("InProgress", 0, 0)]
    [InlineData("Unassigned", 0, 0)]
    [InlineData("Completed", 0, 1)]
    [InlineData("Cancelled", 0, 1)]
    [InlineData("InProgress", -1, 1)]
    public async Task Standalone_warning_log_creates_cleaning_only_when_no_open_cleaning_exists_for_the_day(
        string existingStatus, int existingDayOffset, int expectedNewCleanings)
    {
        await using var fixture = await StaffWorkPatternTestFixture.CreateAsync();
        var context = fixture.Context;
        var now = fixture.Clock.GetUtcNow().UtcDateTime;
        var lifeguardRoleId = await context.Roles.AsNoTracking()
            .Where(item => item.Name.ToUpper() == "LIFEGUARD" && item.IsDeleted != true)
            .Select(item => item.Id).FirstAsync();
        var lifeguardId = Guid.NewGuid();
        var suffix = Guid.NewGuid().ToString("N");
        var lifeguard = new User
        {
            Id = lifeguardId,
            Username = $"cleaning-dedup-{suffix}",
            Email = $"cleaning-dedup-{suffix}@example.test",
            Phone = $"09{Random.Shared.Next(10_000_000, 99_999_999)}",
            RoleId = lifeguardRoleId,
            Status = "Active",
            IsDeleted = false,
            PasswordHash = "synthetic-test-only",
            CreatedAt = now,
            UpdatedAt = now
        };
        var employee = new Employee
        {
            UserId = lifeguardId,
            User = lifeguard,
            JoinDate = fixture.Today,
            Status = "Working",
            CreatedAt = now,
            UpdatedAt = now
        };
        var assignment = new EmployeeShift
        {
            Id = Guid.NewGuid(),
            EmployeeId = lifeguardId,
            ShiftId = fixture.AfternoonShiftId,
            WorkDate = fixture.Today,
            Status = "Scheduled",
            CreatedAt = now,
            UpdatedAt = now
        };
        var earlierLog = CreateStandaloneWarningLog(lifeguardId, now.AddMinutes(-30));
        var existingCleaning = new PoolDutySchedule
        {
            Id = Guid.NewGuid(),
            TaskType = PoolDutyTaskTypes.Cleaning,
            DutyDate = fixture.Today.AddDays(existingDayOffset),
            Status = existingStatus,
            AssignmentType = "Auto",
            TriggerWaterQualityLogId = earlierLog.Id,
            Revision = 1,
            CreatedAt = now,
            UpdatedAt = now
        };
        var newLog = CreateStandaloneWarningLog(lifeguardId, now);

        context.Users.Add(lifeguard);
        context.Employees.Add(employee);
        context.EmployeeShifts.Add(assignment);
        context.WaterQualityLogs.Add(earlierLog);
        await context.SaveChangesAsync();
        context.PoolDutySchedules.Add(existingCleaning);
        await context.SaveChangesAsync();

        try
        {
            var operations = new WaterQualityOperations(context, fixture.Clock);
            await operations.CreateWaterQualityLogAsync(newLog, default, null);

            var newCleanings = await context.PoolDutySchedules.AsNoTracking()
                .Where(item => item.TaskType == PoolDutyTaskTypes.Cleaning
                    && item.TriggerWaterQualityLogId == newLog.Id)
                .ToListAsync();
            Assert.Equal(expectedNewCleanings, newCleanings.Count);
            Assert.All(newCleanings, item => Assert.Equal(fixture.Today, item.DutyDate));

            var untouched = await context.PoolDutySchedules.AsNoTracking()
                .SingleAsync(item => item.Id == existingCleaning.Id);
            Assert.Equal(earlierLog.Id, untouched.TriggerWaterQualityLogId);
            Assert.Equal(existingStatus, untouched.Status);
            Assert.True(await context.WaterQualityLogs.AnyAsync(item => item.Id == newLog.Id));
        }
        finally
        {
            context.ChangeTracker.Clear();
            var cleanings = await context.PoolDutySchedules
                .Where(item => item.TriggerWaterQualityLogId == newLog.Id
                    || item.TriggerWaterQualityLogId == earlierLog.Id).ToListAsync();
            var cleaningIds = cleanings.Select(item => item.Id).ToList();
            var deliveries = await context.StaffScheduleDeliveries
                .Where(item => cleaningIds.Contains(item.OperationId)).ToListAsync();
            var notifications = await context.Notifications.Where(item => item.UserId == lifeguardId).ToListAsync();
            context.StaffScheduleDeliveries.RemoveRange(deliveries);
            context.Notifications.RemoveRange(notifications);
            await context.SaveChangesAsync();
            context.PoolDutySchedules.RemoveRange(cleanings);
            await context.SaveChangesAsync();
            var logs = await context.WaterQualityLogs
                .Where(item => item.Id == newLog.Id || item.Id == earlierLog.Id).ToListAsync();
            context.WaterQualityLogs.RemoveRange(logs);
            await context.SaveChangesAsync();
            context.ChangeTracker.Clear();
            var assignmentToDelete = await context.EmployeeShifts.SingleAsync(item => item.Id == assignment.Id);
            var employeeToDelete = await context.Employees.SingleAsync(item => item.UserId == lifeguardId);
            var userToDelete = await context.Users.SingleAsync(item => item.Id == lifeguardId);
            context.EmployeeShifts.Remove(assignmentToDelete);
            context.Employees.Remove(employeeToDelete);
            context.Users.Remove(userToDelete);
            await context.SaveChangesAsync();
        }
    }

    private static WaterQualityLog CreateStandaloneWarningLog(Guid inspectorId, DateTime inspectionTime) => new()
    {
        Id = Guid.NewGuid(),
        InspectedBy = inspectorId,
        InspectionTime = inspectionTime,
        PhValue = 7.0m,
        FreeChlorineMgL = 0.2m,
        IsWaterClear = true,
        Source = "Manual",
        Status = "Warning",
        CreatedAt = inspectionTime
    };
}
