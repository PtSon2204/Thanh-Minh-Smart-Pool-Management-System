using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SmartPool.API.Authorization;
using SmartPool.Application.Features.SafetyMonitoring;

namespace SmartPool.IntegrationTests.SafetyMonitoring;

public sealed partial class SafetyMonitoringTests
{
    // Substitute only the decoded AI detections. The same long-lived production
    // engine consumes the actual shared options before and after the HTTP save.
    private static void AddObservationBoundary(IServiceCollection services) => services.AddSingleton(provider =>
        new RiskDecisionEngine(provider.GetRequiredService<IOptions<RiskOptions>>().Value));

    private void MapObservationBoundary(WebApplication app) => app.MapPost("/test/safety/observations",
        async (ControlledObservation input, RiskDecisionEngine engine, ISafetyMonitoringService service) =>
        {
            var decisions = engine.Observe(input.Seconds,
                [new("threshold-track", "drowning", input.Confidence, [.1, .1, .3, .5])]);
            var alerts = new List<AlertDto>();
            foreach (var decision in decisions)
                alerts.Add((await service.RecordAsync(new(cameraId, decision, input.Confidence, DateTime.UtcNow,
                    "https://example.test/controlled-detection.jpg"), default)).Alert);
            return Results.Ok(new { decisions = decisions.Count, alerts });
        }).RequireAuthorization(AuthorizationPolicies.SafetyOperators);

    private sealed record ControlledObservation(double Seconds, double Confidence);
}
