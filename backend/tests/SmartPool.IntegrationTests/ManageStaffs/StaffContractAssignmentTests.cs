using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SmartPool.Application.Features.ManageStaffs;
using SmartPool.Application.Features.ManageStaffs.Commands.AssignShift;
using SmartPool.Application.Features.ManageStaffs.Commands.AssignShiftBatch;
using SmartPool.Application.Features.ManageStaffs.WorkPatterns;
using SmartPool.Domain.Entities;

namespace SmartPool.IntegrationTests.ManageStaffs;

public sealed class StaffContractAssignmentTests
{
    [Fact]
    public async Task SingleAndBatchRespectEffectiveContractsAndRollbackInvalidBatch()
    {
        await using var f = await StaffWorkPatternTestFixture.CreateAsync();
        var start = f.Today.AddDays(3);
        var end = start.AddDays(3);
        var renewalStart = end.AddDays(2);
        var renewalEnd = renewalStart.AddDays(3);
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        StaffScheduleChange Pattern(DateOnly effective, DateOnly from, DateOnly through, long version) => new() {
            EmployeeId = f.EmployeeId, Kind = "Pattern", EffectiveFrom = effective, AppliedVersion = version,
            ContractJson = JsonSerializer.Serialize(new ContractTerms("FULL_TIME", from, through,
                Enumerable.Range(1, 7).Select(day => new WeeklyPatternDay(day, [f.MorningShiftId])).ToArray()), json),
            CreatedBy = f.AdminId, CreatedAtUtc = f.Clock.GetUtcNow().UtcDateTime
        };
        f.Context.StaffScheduleChanges.AddRange(Pattern(start, start, end, 1), Pattern(renewalStart, renewalStart, renewalEnd, 2));
        await f.Context.SaveChangesAsync();
        AssignShiftCommand Single(DateOnly date) => new() { EmployeeId = f.EmployeeId, ShiftId = f.MorningShiftId, WorkDate = date };
        AssignShiftBatchItem Item(DateOnly date) => new() { EmployeeId = f.EmployeeId, ShiftId = f.AfternoonShiftId, WorkDate = date };
        await Assert.ThrowsAsync<StaffConflictException>(() => f.Operations.AssignShiftAsync(Single(start.AddDays(-1)), default));
        await Assert.ThrowsAsync<StaffConflictException>(() => f.Operations.AssignShiftAsync(Single(end.AddDays(1)), default));
        await Assert.ThrowsAsync<StaffConflictException>(() => f.Operations.AssignShiftAsync(Single(renewalEnd.AddDays(1)), default));
        foreach (var date in new[] { start, start.AddDays(1), end, renewalStart, renewalEnd })
            Assert.Equal(date, (await f.Operations.AssignShiftAsync(Single(date), default)).WorkDate);
        var before = await f.Context.EmployeeShifts.AsNoTracking().CountAsync(x => x.EmployeeId == f.EmployeeId);
        var error = await Assert.ThrowsAsync<AssignShiftBatchConflictException>(() => f.Operations.AssignShiftBatchAsync(
            new AssignShiftBatchCommand { Assignments = [Item(start), Item(end.AddDays(1))] }, default));
        Assert.Contains(error.Conflicts, x => x.Code == "contract_date_ineligible");
        Assert.Equal(before, await f.Context.EmployeeShifts.AsNoTracking().CountAsync(x => x.EmployeeId == f.EmployeeId));
        var accepted = await f.Operations.AssignShiftBatchAsync(new AssignShiftBatchCommand {
            Assignments = [Item(start), Item(end), Item(renewalStart), Item(renewalEnd)] }, default);
        Assert.Equal(4, accepted.Count);
    }
}
