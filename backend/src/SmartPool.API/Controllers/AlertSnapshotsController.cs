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
        AlertDto alert;
        try { alert = await sender.Send(new GetAlertQuery(id), ct); }
        catch (KeyNotFoundException) { return NotFound(); }
        var owner = files.PathFor($"{assetId:N}-owner.txt");
        var image = files.PathFor($"{assetId:N}.jpg");
        Response.Headers.CacheControl = "private, no-store";
        IActionResult ArchivedOrMissing() => LocalSnapshotUrl.IsArchivedAsset(alert.ImageUrl, assetId)
            ? Redirect(alert.ImageUrl!) : NotFound();
        try
        {
            if (!System.IO.File.Exists(owner)) return ArchivedOrMissing();
            if (await System.IO.File.ReadAllTextAsync(owner, ct) != id.ToString("D")) return NotFound();
            // Keep the open handle alive through the response even if cleanup unlinks
            // the file. A deferred PhysicalFile open would race with that deletion.
            return File(new FileStream(image, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete), "image/jpeg");
        }
        catch (FileNotFoundException) { return ArchivedOrMissing(); }
        catch (DirectoryNotFoundException) { return ArchivedOrMissing(); }
    }
}
