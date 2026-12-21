using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SmartPool.Application.Features.SafetyMonitoring;
using SmartPool.Infrastructure.Persistence.DbContext;
using SmartPool.IntegrationTests.ManageEquipments;

namespace SmartPool.IntegrationTests.SafetyMonitoring;

public sealed partial class SafetyMonitoringTests
{
    [NativeSafetyFact(DisplayName = "CAM-ST-019-01 | NativeCameraHttp_RegistersDecodedSource_RejectsDuplicate_AndStopsAndRestartsAnalysisOnStatusChange"), Trait("PlanId", "CAM-01"), Trait("PlanId", "CAM-02"), Trait("PlanId", "CAM-05"), Trait("PlanId", "CAM-06")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "CAM-ST-019-01")]
    public async Task NativeCameraHttp_RegistersDecodedSource_RejectsDuplicate_AndStopsAndRestartsAnalysisOnStatusChange()
    {
        await using var source = await LocalRtspCamera.StartAsync(CameraTestEnvironment.GetRequiredFfmpeg());
        await using var app = await ApiAsync(native: true, simulator: new Uri(source.Url));
        try
        {
            using var client = new HttpClient
            {
                BaseAddress = new(app.Urls.Single())
            };
            var request = new
            {
                name = "HTTP native camera",
                category = "Camera",
                location = "Native Pool",
                cameraConnection = new
                {
                    protocol = "RTSP",
                    streamUrl = source.Url
                }
            };
            client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "LIFEGUARD"));
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/equipments", request)).StatusCode);
            client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "ADMIN"));
            var response = await client.PostAsJsonAsync("/api/equipments", request);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var id = body.RootElement.GetProperty("id").GetGuid();
            Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync("/api/equipments", request)).StatusCode);
            var frame = await client.GetAsync($"/api/equipments/{id}/camera/frame");
            Assert.Equal(HttpStatusCode.OK, frame.StatusCode);
            Assert.Equal("image/jpeg", frame.Content.Headers.ContentType!.MediaType);
            Assert.True((await frame.Content.ReadAsByteArrayAsync()).Length > 4);
            var state = app.Services.GetRequiredService<SmartPool.Infrastructure.SafetyMonitoring.CameraAnalysisState>();
            await EventuallyAsync(() => Task.FromResult(state.Get(id).State == "Connected"), 90);
            var analysis = await client.GetFromJsonAsync<CameraAnalysisDto>($"/api/cameras/{id}/analysis");
            Assert.Equal(id, analysis!.CameraId);
            Assert.NotNull(analysis.TrackingSession);
            Assert.NotNull(analysis.RtpTimestamp);
            var paired = await client.GetAsync($"/api/cameras/{id}/analysis/frame?frameId={analysis.FrameId}");
            Assert.Equal(HttpStatusCode.OK, paired.StatusCode);
            Assert.True(paired.Headers.CacheControl!.NoStore);
            Assert.Equal(HttpStatusCode.NoContent, (await client.PatchAsJsonAsync($"/api/equipments/{id}/status", new { status = "Inactive" })).StatusCode);
            await EventuallyAsync(() => Task.FromResult(state.Get(id).FrameId == null));
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync($"/api/equipments/{id}/camera/frame")).StatusCode);
            using var filtered = JsonDocument.Parse(await client.GetStringAsync($"/api/cameras?cameraId={id}"));
            Assert.Empty(filtered.RootElement.GetProperty("items").EnumerateArray());
            Assert.Equal(HttpStatusCode.NoContent, (await client.PatchAsJsonAsync($"/api/equipments/{id}/status", new { status = "Active" })).StatusCode);
            await EventuallyAsync(() => Task.FromResult(state.Get(id).State == "Connected"), 90);
            await using var verify = new SmartPoolDbContext(options);
            Assert.Equal(1, await verify.Equipments.CountAsync(x => x.Name == "HTTP native camera"));
            var equipment = await verify.Equipments.AsNoTracking().SingleAsync(x => x.Id == id);
            Assert.Equal("Active", equipment.Status);
            Assert.DoesNotContain(source.Url, equipment.Metadata!);
            Assert.Empty(await verify.Warnings.Where(x => x.CamId == id).ToListAsync());
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact(DisplayName = "CAM-IT-006-01 | CameraHttpList_KeepsMaintenance_ExcludesInactive_AndMarksBrowserUnavailable"), Trait("PlanId", "CAM-03")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "CAM-IT-006-01")]
    public async Task CameraHttpList_KeepsMaintenance_ExcludesInactive_AndMarksBrowserUnavailable()
    {
        await using var app = await ApiAsync();
        try
        {
            var browser = Guid.NewGuid();
            var maintenance = Guid.NewGuid();
            var inactive = Guid.NewGuid();
            await using (var db = new SmartPoolDbContext(options))
            {
                db.Equipments.AddRange(new() { Id = browser, Name = "Browser Camera", Category = "Camera", Status = "Active", Location = "Local", Metadata = "{\"_camera\":{\"source\":\"Browser\"}}" }, new() { Id = maintenance, Name = "Maintenance Camera", Category = "Camera", Status = "Maintenance", Location = "Repair" }, new() { Id = inactive, Name = "Inactive Camera", Category = "Camera", Status = "Inactive", Location = "Hidden" });
                await db.SaveChangesAsync();
            }

            using var client = new HttpClient
            {
                BaseAddress = new(app.Urls.Single())
            };
            client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "LIFEGUARD"));
            using var response = JsonDocument.Parse(await client.GetStringAsync("/api/cameras?pageSize=16"));
            var rows = response.RootElement.GetProperty("items").EnumerateArray().ToArray();
            Assert.Equal(3, response.RootElement.GetProperty("totalCount").GetInt32());
            Assert.Contains(rows, x => x.GetProperty("id").GetGuid() == maintenance);
            Assert.DoesNotContain(rows, x => x.GetProperty("id").GetGuid() == inactive);
            var local = Assert.Single(rows, x => x.GetProperty("id").GetGuid() == browser);
            Assert.Equal("Browser", local.GetProperty("source").GetString());
            Assert.Equal("Unavailable", local.GetProperty("connectionStatus").GetString());
            Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/cameras?pageSize=17")).StatusCode);
        }
        finally
        {
            await app.StopAsync();
        }
    }
}
