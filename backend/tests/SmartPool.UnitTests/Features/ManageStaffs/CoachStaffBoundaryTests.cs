using Microsoft.EntityFrameworkCore;
using SmartPool.Application.Features.ManageStaffs.Queries.GetStaffs;
using SmartPool.Application.Interfaces.Services;
using SmartPool.Infrastructure.Persistence.DbContext;
using SmartPool.Infrastructure.Services;

namespace SmartPool.UnitTests.Features.ManageStaffs;

public sealed class CoachStaffBoundaryTests
{
    [Theory]
    [InlineData("CUSTOMER")]
    [InlineData("COACH")]
    [InlineData("coach")]
    public async Task NonStaffRole_DoesNotReadEmployeeContracts(string role)
    {
        // No database provider: an accidental employee query must fail this test.
        await using var context = new SmartPoolDbContext(new DbContextOptionsBuilder<SmartPoolDbContext>().Options);
        var policy = new StaffContractAccessPolicy(context, TimeProvider.System);

        var decision = await policy.EvaluateAsync(Guid.NewGuid(), role);

        Assert.Equal(StaffContractState.Exempt, decision.State);
        Assert.True(decision.IsAllowed);
        Assert.False(decision.HasContract);
    }

    [Theory]
    [InlineData("COACH", false)]
    [InlineData("coach", false)]
    [InlineData("CUSTOMER", false)]
    [InlineData("SALES", true)]
    [InlineData("LIFEGUARD", true)]
    [InlineData("ADMIN", true)]
    public void StaffListRoleFilter_ExcludesCoachAndCustomer(string role, bool expected)
    {
        var result = new GetStaffsValidator().Validate(new GetStaffsQuery
        {
            RoleName = role, PageIndex = 1, PageSize = 10
        });

        Assert.Equal(expected, result.IsValid);
    }
}
