using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SmartPool.Application.Features.SafetyMonitoring;
using SmartPool.Infrastructure.Persistence.DbContext;
using SmartPool.Infrastructure.SafetyMonitoring;

namespace SmartPool.IntegrationTests.SafetyMonitoring;

public sealed partial class SafetyMonitoringTests
{
    [NativeSafetyFact]
    public async Task LocalSnapshotRenderer_TwoRawFramesHaveBoxesBeforeBackgroundUploadsFinish()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var uploads = 0;
        await using var remote = UploadEndpoint(async context =>
        {
            var form = await context.Request.ReadFormAsync();
            if (Interlocked.Increment(ref uploads) == 2) entered.TrySetResult();
            await release.Task.WaitAsync(context.RequestAborted);
            await context.Response.WriteAsJsonAsync(new { secure_url = $"https://example.test/renderer-{form["public_id"]}.jpg" });
        });
        await remote.StartAsync();
        await using var app = await ApiAsync(configureTestServices: services => ConfigureUploadEndpoint(services, remote));
        try
        {
            var queue = app.Services.GetRequiredService<AlertSnapshotQueue>();
            var jpeg = await File.ReadAllBytesAsync(Path.Combine(RepositoryRoot(), "frontend/thanh-minh-smart-pool/src/assets/anh-be-boi.jpg"));
            await queue.StageAsync(Event(episode: "renderer-first"), jpeg, default);
            await queue.StageAsync(Event(episode: "renderer-next"), jpeg, default);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(20));

            await using var db = new SmartPoolDbContext(options);
            var alerts = await db.Warnings.AsNoTracking().ToListAsync();
            Assert.Equal(2, alerts.Count);
            Assert.All(alerts, alert => Assert.True(LocalSnapshotUrl.IsValid(alert.ImageUrl)));
            Assert.False(release.Task.IsCompleted);

            using var client = new HttpClient { BaseAddress = new(app.Urls.Single()) };
            client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "ADMIN"));
            var rendered = await client.GetByteArrayAsync(alerts[0].ImageUrl);
            Assert.NotEqual(jpeg, rendered);
            var inspect = new ProcessStartInfo(Environment.GetEnvironmentVariable("SMARTPOOL_SAFETY_TEST_PYTHON")!)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            inspect.ArgumentList.Add("-c");
            inspect.ArgumentList.Add("import sys,cv2,numpy as np; im=cv2.imdecode(np.frombuffer(sys.stdin.buffer.read(),np.uint8),1); h,w=im.shape[:2]; p=im[int(.2*h):int(.4*h),int(.1*w):int(.1*w)+3]; print(int(((p[:,:,2]>180)&(p[:,:,1]>55)&(p[:,:,1]<180)&(p[:,:,0]<100)).sum()))");
            using var pixels = Process.Start(inspect)!;
            var output = pixels.StandardOutput.ReadToEndAsync();
            var errors = pixels.StandardError.ReadToEndAsync();
            await pixels.StandardInput.BaseStream.WriteAsync(rendered);
            pixels.StandardInput.Close();
            await pixels.WaitForExitAsync();
            Assert.True(pixels.ExitCode == 0, await errors);
            Assert.True(int.Parse((await output).Trim()) > 20, "Local JPEG must contain the requested orange WARNING box.");
            Assert.NotEmpty(await client.GetByteArrayAsync(alerts[1].ImageUrl));

            release.TrySetResult();
            await EventuallyAsync(() => Task.FromResult(!queue.PendingFiles().Any()));
            await using var verify = new SmartPoolDbContext(options);
            var archived = await verify.Warnings.AsNoTracking().ToListAsync();
            Assert.Equal(2, archived.Select(x => x.ImageUrl).Distinct().Count());
            Assert.All(archived, alert => Assert.StartsWith("https://example.test/renderer-", alert.ImageUrl));
        }
        finally { release.TrySetResult(); await app.StopAsync(); await remote.StopAsync(); }
    }
}
