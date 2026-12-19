using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SmartPool.API.Authorization;
using SmartPool.Application.Features.SafetyMonitoring;
using SmartPool.Infrastructure.SafetyMonitoring;

namespace SmartPool.API.Controllers;

[ApiController]
[Route("api/alerts/{id:guid}/snapshots")]
[Authorize(Policy = AuthorizationPolicies.SafetyOperators)]
public sealed class AlertSnapshotsController(ISender sender, MonitoringFiles files) : ControllerBase
{
    [HttpGet("{assetId:guid}")]
    public async Task<IActionResult> Get(Guid id, Guid assetId, CancellationToken ct)
    {
        try { await sender.Send(new GetAlertQuery(id), ct); }
        catch (KeyNotFoundException) { return NotFound(); }
        var owner = files.PathFor($"{assetId:N}-owner.txt");
        var image = files.PathFor($"{assetId:N}.jpg");
        if (!System.IO.File.Exists(owner) || !System.IO.File.Exists(image)
            || await System.IO.File.ReadAllTextAsync(owner, ct) != id.ToString("D")) return NotFound();
        Response.Headers.CacheControl = "private, no-store";
        return PhysicalFile(image, "image/jpeg");
    }
}
