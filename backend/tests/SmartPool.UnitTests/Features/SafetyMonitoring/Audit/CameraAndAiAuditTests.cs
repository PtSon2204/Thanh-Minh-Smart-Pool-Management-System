using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.Options;
using SmartPool.Application.Features.ManageEquipments;
using SmartPool.Application.Features.ManageEquipments.Cameras;
using SmartPool.Application.Features.SafetyMonitoring;
using SmartPool.Infrastructure.Cameras;
using SmartPool.Infrastructure.SafetyMonitoring;

namespace SmartPool.UnitTests.Features.SafetyMonitoring.Audit;

public sealed class CameraAndAiAuditTests
{
    [Theory]
    [Trait("Function", "CameraFrameDecoder.DecodeAsync")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [InlineData("CAM-UT-021-01", "D01", "H264", 4, true)]
    [InlineData("CAM-UT-021-02", "D02", "unknown", 4, true)]
    [InlineData("CAM-UT-021-03", "D03", "h264", 4194305, true)]
    public async Task DecodeFrame_InvalidInput_ReturnsNullWithoutProcess(string testCaseId, string utcId, string format, int length, bool returnsNull)
    {
        _ = testCaseId;
        _ = utcId; // Stable case ID appears in the xUnit/TRX display name.
        var decoder = new CameraFrameDecoder(Options.Create(new CameraOptions()));
        if (returnsNull)
            Assert.Null(await decoder.DecodeAsync(new byte[length], format, default));
        else
        {
            var ex = await Assert.ThrowsAsync<CameraConnectionException>(() => decoder.DecodeAsync(new byte[length], format, default));
            Assert.Equal("NotConfigured", ex.Code);
        }
    }

    [Theory]
    [Trait("Function", "CameraFrameDecoder.DecodeAsync")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-68")]
    [Trait("TestLevel", "Unit")]
    [InlineData("CAM-UT-021-04", "D04", "h264", 4194304, false)]
    [InlineData("CAM-UT-021-05", "D05", "hevc", 4, false)]
    [InlineData("CAM-UT-021-06", "D06", "mjpeg", 0, false)]
    public async Task DecodeFrame_ValidInputWithoutFfmpeg_ReportsMissingConfiguration(string testCaseId, string utcId, string format, int length, bool returnsNull)
    {
        _ = testCaseId;
        _ = utcId; // Stable case ID appears in the xUnit/TRX display name.
        var decoder = new CameraFrameDecoder(Options.Create(new CameraOptions()));
        if (returnsNull)
            Assert.Null(await decoder.DecodeAsync(new byte[length], format, default));
        else
        {
            var ex = await Assert.ThrowsAsync<CameraConnectionException>(() => decoder.DecodeAsync(new byte[length], format, default));
            Assert.Equal("NotConfigured", ex.Code);
        }
    }

    [Theory]
    [InlineData("CAM-UT-022-01", "D07", false, 0, 1000)]
    [InlineData("CAM-UT-022-02", "D08", false, 1, 1000)]
    [InlineData("CAM-UT-022-03", "D09", false, 60, 60000)]
    [InlineData("CAM-UT-022-04", "D10", false, 61, 60000)]
    [InlineData("CAM-UT-022-05", "D11", true, 99, 100)]
    [InlineData("CAM-UT-022-06", "D12", true, 100, 100)]
    [InlineData("CAM-UT-022-07", "D13", true, 2000, 2000)]
    [InlineData("CAM-UT-022-08", "D14", true, 2001, 2000)]
    [Trait("Function", "CameraOptions.GetReconnectDelay")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    public void GetReconnectDelay_ClampLimits_ReturnsBoundedDelay(string testCaseId, string utcId, bool simulator, int configured, int milliseconds)
    {
        _ = testCaseId;
        _ = utcId; // Stable case ID appears in the xUnit/TRX display name.
        var options = new CameraOptions
        {
            ReconnectDelaySeconds = configured,
            SimulatorReconnectDelayMilliseconds = configured
        };
        Assert.Equal(TimeSpan.FromMilliseconds(milliseconds), options.GetReconnectDelay(simulator));
    }

    [Theory]
    [InlineData("CAM-UT-023-01", "D15", "0.0.0.0")]
    [InlineData("CAM-UT-023-02", "D16", "169.254.1.2")]
    [InlineData("CAM-UT-023-03", "D17", "224.0.0.1")]
    [Trait("Function", "CameraAddressPolicy.ValidateAsync")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    public async Task ValidateAsync_UnsafeLiteralEvenWhenAllowlisted_RejectsWithoutDns(string testCaseId, string utcId, string host)
    {
        _ = testCaseId;
        _ = utcId; // Stable case ID appears in the xUnit/TRX display name.
        var policy = new CameraAddressPolicy(Options.Create(new CameraOptions { AllowedEndpoints = [new() { Host = host, Port = 554 }] }));
        var ex = await Assert.ThrowsAsync<CameraConnectionException>(() => policy.ValidateAsync(new() { StreamUrl = $"rtsp://{host}:554/live" }, default));
        Assert.Equal("AddressNotAllowed", ex.Code);
    }

    [Theory]
    [InlineData("CAM-UT-024-01", "D18", 14.999999, true)]
    [InlineData("CAM-UT-024-02", "D19", 15, true)]
    [InlineData("CAM-UT-024-03", "D20", 15.000001, false)]
    [Trait("Function", "LiveCameraSelection.Select")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    public void Select_ReconnectGraceBoundary_RetainsRunningCameraThroughInclusiveLimit(string testCaseId, string utcId, double age, bool retained)
    {
        _ = testCaseId;
        _ = utcId; // Stable case ID appears in the xUnit/TRX display name.
        var id = Guid.NewGuid();
        var now = new DateTimeOffset(2026, 11, 20, 0, 0, 0, TimeSpan.Zero);
        var result = LiveCameraSelection.Select([(id, new CameraConnectionStatus("Disconnected", now.AddSeconds(-age)))], new HashSet<Guid> { id }, 1, now, TimeSpan.FromSeconds(15));
        Assert.Equal(retained ? new[] { id } : [], result);
    }

    [Theory]
    [InlineData("CAM-UT-025-01", "D21", "{\"detections\":[]}", "empty")]
    [InlineData("CAM-UT-025-02", "D22", "{\"detections\":null}", "empty")]
    [InlineData("CAM-UT-025-03", "D23", "{}", "missing")]
    [InlineData("CAM-UT-025-04", "D24", "{\"detections\":\"bad\"}", "invalid")]
    [InlineData("CAM-UT-025-05", "D25", "{\"detections\":[{\"trackId\":\"7\",\"class\":\"drowning\",\"confidence\":0.8,\"box\":[0,0,1,1]}]}", "valid")]
    [Trait("Function", "AiWorkerClient.Detections")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    public void Detections_ProtocolResponse_ParsesOrReportsSchemaFailureWithoutWorker(string testCaseId, string utcId, string json, string expected)
    {
        _ = testCaseId;
        _ = utcId; // Stable case ID appears in the xUnit/TRX display name.
        using var document = JsonDocument.Parse(json);
        // Match the repository's existing reflection approach for internal pure parsers.
        var method = typeof(MonitoringOptions).Assembly.GetType("SmartPool.Infrastructure.SafetyMonitoring.AiWorkerClient")!.GetMethod("Detections", BindingFlags.Public | BindingFlags.Static)!;
        if (expected is "missing" or "invalid")
        {
            var error = Assert.Throws<TargetInvocationException>(() => method.Invoke(null, [document]));
            if (expected == "missing")
                Assert.IsType<KeyNotFoundException>(error.InnerException);
            else
                Assert.IsType<JsonException>(error.InnerException);
        }
        else
        {
            var result = (TrackedDetection[])method.Invoke(null, [document])!;
            if (expected == "empty")
                Assert.Empty(result);
            else
            {
                var detection = Assert.Single(result);
                Assert.Equal("7", detection.TrackId);
                Assert.Equal(.8, detection.Confidence);
                Assert.Equal(new double[] { 0, 0, 1, 1 }, detection.Box);
            }
        }
    }
}
