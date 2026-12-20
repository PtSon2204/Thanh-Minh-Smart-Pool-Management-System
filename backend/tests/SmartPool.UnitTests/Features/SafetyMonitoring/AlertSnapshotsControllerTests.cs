using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Moq;
using SmartPool.API.Controllers;
using SmartPool.Application.Features.SafetyMonitoring;
using SmartPool.Infrastructure.SafetyMonitoring;

namespace SmartPool.UnitTests.Features.SafetyMonitoring;

public sealed class AlertSnapshotsControllerTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "SmartPool-snapshot-response-" + Guid.NewGuid().ToString("N"));

    private (AlertSnapshotsController Controller, MonitoringFiles Files, Guid Alert, Guid Asset) Setup()
    {
        var alert = Guid.NewGuid(); var asset = Guid.NewGuid();
        var files = new MonitoringFiles(Options.Create(new MonitoringOptions { StoragePath = directory }), Mock.Of<IHostEnvironment>());
        var dto = new AlertDto(alert, null, "Camera", "Pool", "1", "episode", "CRITICAL", "PENDING",
            $"https://example.test/{asset:N}.jpg", "COMPLETED", null, null, null, DateTime.UtcNow);
        var sender = new Mock<ISender>();
        sender.Setup(x => x.Send(It.IsAny<GetAlertQuery>(), It.IsAny<CancellationToken>())).ReturnsAsync(dto);
        var controller = new AlertSnapshotsController(sender.Object, files) { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };
        return (controller, files, alert, asset);
    }

    [Fact]
    public async Task ResponseAlreadyOpened_RemainsReadableWhenCleanupDeletesLocalFile()
    {
        var (controller, files, alert, asset) = Setup();
        var path = files.PathFor($"{asset:N}.jpg");
        await System.IO.File.WriteAllBytesAsync(path, [1, 2, 3, 4]);
        await System.IO.File.WriteAllTextAsync(files.PathFor($"{asset:N}-owner.txt"), alert.ToString("D"));
        var result = Assert.IsType<FileStreamResult>(await controller.Get(alert, asset, default));
        await using var stream = result.FileStream;
        System.IO.File.Delete(path);
        using var output = new MemoryStream(); await stream.CopyToAsync(output);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, output.ToArray());
    }

    [Fact]
    public async Task ExistingWrongOwner_StillReturnsNotFoundEvenWhenArchiveNameMatches()
    {
        var (controller, files, alert, asset) = Setup();
        await System.IO.File.WriteAllBytesAsync(files.PathFor($"{asset:N}.jpg"), [1]);
        await System.IO.File.WriteAllTextAsync(files.PathFor($"{asset:N}-owner.txt"), Guid.NewGuid().ToString("D"));
        Assert.IsType<NotFoundResult>(await controller.Get(alert, asset, default));
    }

    public void Dispose()
    {
        if (!Directory.Exists(directory)) return;
        foreach (var file in Directory.EnumerateFiles(directory)) System.IO.File.Delete(file);
        Directory.Delete(directory);
    }
}
