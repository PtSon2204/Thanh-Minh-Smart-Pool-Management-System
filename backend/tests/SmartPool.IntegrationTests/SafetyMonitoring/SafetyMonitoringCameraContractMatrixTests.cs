using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SmartPool.Application.Features.ManageEquipments;
using SmartPool.Application.Features.ManageEquipments.Cameras;
using SmartPool.Application.Interfaces.Services;
using SmartPool.Infrastructure.Persistence.DbContext;
using SmartPool.IntegrationTests.ManageEquipments;
using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;

namespace SmartPool.IntegrationTests.SafetyMonitoring;

public sealed partial class SafetyMonitoringTests
{
    [Theory, Trait("PlanId", "CAM-02")]
    [InlineData("CAM-IT-007-01", "Duplicate", 409)]
    [InlineData("CAM-IT-007-02", "AddressNotAllowed", 400)]
    [InlineData("CAM-IT-007-03", "InvalidConfiguration", 400)]
    [InlineData("CAM-IT-007-04", "NotConfigured", 503)]
    [InlineData("CAM-IT-007-05", "Capacity", 503)]
    [InlineData("CAM-IT-007-06", "AuthenticationFailed", 422)]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Integration")]
    public async Task CameraHttpFailureMatrix_MapsConnectionFailures_WithoutPersistingRejectedEquipment(string testCaseId, string code, int status)
    {
        _ = testCaseId;
        await using var app = await ApiAsync(configureTestServices: services =>
        {
            services.RemoveAll<ICameraService>();
            services.AddSingleton<ICameraService>(new RejectedCameraRegistration(code));
        });
        try
        {
            using var http = new HttpClient
            {
                BaseAddress = new(app.Urls.Single())
            };
            http.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "ADMIN"));
            var response = await http.PostAsJsonAsync("/api/equipments", new { name = "Rejected test camera", category = "Camera", location = "Failure Matrix", cameraConnection = new { protocol = "RTSP", streamUrl = "rtsp://127.0.0.1:18554/matrix" } });
            Assert.Equal((HttpStatusCode)status, response.StatusCode);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal(code, json.RootElement.GetProperty("code").GetString());
            await using var verify = new SmartPoolDbContext(options);
            Assert.False(await verify.Equipments.AnyAsync(x => x.Name == "Rejected test camera"));
            Assert.Equal(1, await verify.Equipments.CountAsync());
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [NativeSafetyFact(DisplayName = "CAM-ST-020-01 | CameraHttpViewOwnership_AllowsBothOperators_AndWrongOwnerDeleteDoesNotCloseTheView"), Trait("PlanId", "CAM-04")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "CAM-ST-020-01")]
    public async Task CameraHttpViewOwnership_AllowsBothOperators_AndWrongOwnerDeleteDoesNotCloseTheView()
    {
        await using var source = await LocalRtspCamera.StartAsync(CameraTestEnvironment.GetRequiredFfmpeg());
        await using var app = await ApiAsync(simulator: new Uri(source.Url));
        using var admin = new HttpClient
        {
            BaseAddress = new(app.Urls.Single())
        };
        using var guard = new HttpClient
        {
            BaseAddress = admin.BaseAddress
        };
        var peers = new List<RTCPeerConnection>();
        Guid id = Guid.Empty, adminView = Guid.Empty, guardView = Guid.Empty;
        try
        {
            admin.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "ADMIN"));
            guard.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "LIFEGUARD"));
            var created = await admin.PostAsJsonAsync("/api/equipments", new { name = "HTTP owner camera", category = "Camera", cameraConnection = new { protocol = "RTSP", streamUrl = source.Url } });
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            using var payload = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
            id = payload.RootElement.GetProperty("id").GetGuid();
            var endpoint = $"/api/equipments/{id}/camera/views";
            Assert.Equal(HttpStatusCode.OK, (await guard.GetAsync(endpoint)).StatusCode);
            async Task<(Guid View, Func<int> Frames)> Open(HttpClient client)
            {
                var peer = new RTCPeerConnection(new RTCConfiguration { X_ICEIncludeAllInterfaceAddresses = true, X_GatherTimeoutMs = 10000 });
                peers.Add(peer);
                peer.addTrack(new MediaStreamTrack(new VideoFormat(VideoCodecsEnum.H264, 96, 90000, "packetization-mode=1;profile-level-id=42e01f;level-asymmetry-allowed=1"), MediaStreamStatusEnum.RecvOnly));
                var count = 0;
                peer.OnVideoFrameReceived += (_, _, bytes, _) =>
                {
                    if (bytes.Length > 0)
                        Interlocked.Increment(ref count);
                };
                var offer = peer.createOffer(new RTCOfferOptions { X_WaitForIceGatheringToComplete = true });
                await peer.setLocalDescription(offer);
                var response = await client.PostAsJsonAsync(endpoint, new { type = "offer", sdp = offer.sdp });
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                var view = await response.Content.ReadFromJsonAsync<CameraView>();
                Assert.NotNull(view);
                Assert.DoesNotContain("rtsp:", view.Sdp);
                Assert.Equal(SetDescriptionResultEnum.OK, peer.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.answer, sdp = view.Sdp }));
                await EventuallyAsync(() => Task.FromResult(Volatile.Read(ref count) > 0));
                return (view.ViewId, () => Volatile.Read(ref count));
            }

            var first = await Open(admin);
            adminView = first.View;
            var second = await Open(guard);
            guardView = second.View;
            Assert.Equal(HttpStatusCode.Gone, (await guard.GetAsync($"{endpoint}/{adminView}")).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await guard.DeleteAsync($"{endpoint}/{adminView}")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"{endpoint}/{adminView}")).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"{endpoint}/{adminView}")).StatusCode);
            var before = second.Frames();
            await EventuallyAsync(() => Task.FromResult(second.Frames() > before));
            Assert.Equal(HttpStatusCode.OK, (await guard.GetAsync($"{endpoint}/{guardView}")).StatusCode);
            await using var verify = new SmartPoolDbContext(options);
            Assert.Equal("Active", (await verify.Equipments.AsNoTracking().SingleAsync(x => x.Id == id)).Status);
        }
        finally
        {
            if (guardView != Guid.Empty)
                await guard.DeleteAsync($"/api/equipments/{id}/camera/views/{guardView}");
            foreach (var peer in peers)
            {
                peer.Close("Test cleanup");
                peer.Dispose();
            }

            await app.StopAsync();
        }
    }

    private sealed class RejectedCameraRegistration(string code) : ICameraService
    {
        public Task<string> GetIdentityAsync(CameraConnectionConfiguration configuration, CancellationToken ct) => Task.FromResult("rejected-identity");
        public Task<ICameraRegistration> PrepareAsync(CameraConnectionConfiguration configuration, CancellationToken ct) => Task.FromException<ICameraRegistration>(new CameraConnectionException(code, "Controlled camera registration failure"));
        public CameraConnectionStatus GetStatus(Guid id) => new("Disconnected", null);
        public byte[]? GetFrame(Guid id) => null;
    }
}
