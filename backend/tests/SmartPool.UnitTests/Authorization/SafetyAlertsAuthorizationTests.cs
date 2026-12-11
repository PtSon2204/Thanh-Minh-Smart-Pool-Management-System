using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using SmartPool.API.Controllers;
using SmartPool.API.Extensions;
using SmartPool.Application.Interfaces.Services;

namespace SmartPool.UnitTests.Authorization;

public sealed class SafetyAlertsAuthorizationTests
{
    [Theory]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [InlineData("AUTH-UT-001-01", "ADMIN", true, "ActivateAlert")]
    [InlineData("AUTH-UT-001-02", "ADMIN", true, "GetIncidents")]
    [InlineData("AUTH-UT-001-03", "ADMIN", true, "GetIncidentById")]
    [InlineData("AUTH-UT-001-04", "Admin", true, "ActivateAlert")]
    [InlineData("AUTH-UT-001-05", "Admin", true, "GetIncidents")]
    [InlineData("AUTH-UT-001-06", "Admin", true, "GetIncidentById")]
    [InlineData("AUTH-UT-001-07", "admin", true, "ActivateAlert")]
    [InlineData("AUTH-UT-001-08", "admin", true, "GetIncidents")]
    [InlineData("AUTH-UT-001-09", "admin", true, "GetIncidentById")]
    [InlineData("AUTH-UT-001-10", "LIFEGUARD", true, "ActivateAlert")]
    [InlineData("AUTH-UT-001-11", "LIFEGUARD", true, "GetIncidents")]
    [InlineData("AUTH-UT-001-12", "LIFEGUARD", true, "GetIncidentById")]
    [InlineData("AUTH-UT-001-13", "Lifeguard", true, "ActivateAlert")]
    [InlineData("AUTH-UT-001-14", "Lifeguard", true, "GetIncidents")]
    [InlineData("AUTH-UT-001-15", "Lifeguard", true, "GetIncidentById")]
    [InlineData("AUTH-UT-001-16", "lifeguard", true, "ActivateAlert")]
    [InlineData("AUTH-UT-001-17", "lifeguard", true, "GetIncidents")]
    [InlineData("AUTH-UT-001-18", "lifeguard", true, "GetIncidentById")]
    public async Task AuthorizeSafetyEndpoint_OperatorRole_AllowsAction(string testCaseId, string role, bool expected, string action)
    {
        _ = testCaseId;
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(Mock.Of<IRolePermissionReader>());
        services.AddApiAuthorization();
        using var provider = services.BuildServiceProvider();
        var principal = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()), new Claim(ClaimTypes.Role, role) }, "test"));
        var metadata = typeof(SafetyAlertsController).GetCustomAttributes<AuthorizeAttribute>().Concat(typeof(SafetyAlertsController).GetMethod(action)!.GetCustomAttributes<AuthorizeAttribute>());
        var policy = await AuthorizationPolicy.CombineAsync(provider.GetRequiredService<IAuthorizationPolicyProvider>(), metadata);
        Assert.NotNull(policy);
        var result = await provider.GetRequiredService<IAuthorizationService>().AuthorizeAsync(principal, null, policy);
        Assert.Equal(expected, result.Succeeded);
    }

    [Theory]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [InlineData("AUTH-UT-001-19", "CUSTOMER", false, "ActivateAlert")]
    [InlineData("AUTH-UT-001-20", "CUSTOMER", false, "GetIncidents")]
    [InlineData("AUTH-UT-001-21", "CUSTOMER", false, "GetIncidentById")]
    [InlineData("AUTH-UT-001-22", "SALES", false, "ActivateAlert")]
    [InlineData("AUTH-UT-001-23", "SALES", false, "GetIncidents")]
    [InlineData("AUTH-UT-001-24", "SALES", false, "GetIncidentById")]
    [InlineData("AUTH-UT-001-25", "COACH", false, "ActivateAlert")]
    [InlineData("AUTH-UT-001-26", "COACH", false, "GetIncidents")]
    [InlineData("AUTH-UT-001-27", "COACH", false, "GetIncidentById")]
    public async Task AuthorizeSafetyEndpoint_NonOperatorRole_DeniesAction(string testCaseId, string role, bool expected, string action)
    {
        _ = testCaseId;
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(Mock.Of<IRolePermissionReader>());
        services.AddApiAuthorization();
        using var provider = services.BuildServiceProvider();
        var principal = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()), new Claim(ClaimTypes.Role, role) }, "test"));
        var metadata = typeof(SafetyAlertsController).GetCustomAttributes<AuthorizeAttribute>().Concat(typeof(SafetyAlertsController).GetMethod(action)!.GetCustomAttributes<AuthorizeAttribute>());
        var policy = await AuthorizationPolicy.CombineAsync(provider.GetRequiredService<IAuthorizationPolicyProvider>(), metadata);
        Assert.NotNull(policy);
        var result = await provider.GetRequiredService<IAuthorizationService>().AuthorizeAsync(principal, null, policy);
        Assert.Equal(expected, result.Succeeded);
    }
}
