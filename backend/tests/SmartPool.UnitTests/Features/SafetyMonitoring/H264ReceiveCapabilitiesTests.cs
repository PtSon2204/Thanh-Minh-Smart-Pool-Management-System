using System.Reflection;
using SmartPool.Infrastructure.Cameras;

namespace SmartPool.UnitTests.Features.SafetyMonitoring;

public sealed class H264ReceiveCapabilitiesTests
{
    private static readonly Type Profile = typeof(CameraService).Assembly.GetType("SmartPool.Infrastructure.Cameras.CameraH264Profile")!;
    private static bool Receive(string parameters, string source = "42c028", int payload = 96) =>
        (bool)Profile.GetMethod("CanReceive")!.Invoke(null, [$"v=0\r\nm=video 9 UDP/TLS/RTP/SAVPF 96\r\na=rtpmap:96 H264/90000\r\na=fmtp:{payload} {parameters}\r\n", source])!;

    [Theory]
    [InlineData("packetization-mode=1;profile-level-id=42e01f;level-asymmetry-allowed=1", false)]
    [InlineData("packetization-mode=1;profile-level-id=42e01f;level-asymmetry-allowed=1;max-recv-level=e028", true)]
    [InlineData("packetization-mode=1;profile-level-id=42e01f;max-recv-level=e028", false)]
    [InlineData("packetization-mode=1;profile-level-id=42e028", true)]
    [InlineData("packetization-mode=1;profile-level-id=640028", false)]
    [InlineData("packetization-mode=0;profile-level-id=42e028", false)]
    [InlineData("packetization-mode=1;profile-level-id=42e01f;profile-level-id=42e028", false)]
    [InlineData("packetization-mode=1;profile-level-id=42e01f;level-asymmetry-allowed=1;max-recv-level=garbage", false)]
    [Trait("SafetyScope", "true"), Trait("UseCase", "SC-64"), Trait("TestLevel", "Unit")]
    public void Source1080p_RequiresCompatibleReceiveProfileAndLevel(string parameters, bool expected) => Assert.Equal(expected, Receive(parameters));

    [Fact]
    [Trait("SafetyScope", "true"), Trait("UseCase", "SC-64"), Trait("TestLevel", "Unit")]
    public void FmtpForAnotherPayload_CannotGrantReceiveCapabilities() =>
        Assert.False(Receive("packetization-mode=1;profile-level-id=42e028", payload: 97));

    [Theory]
    [InlineData(66, 224, 40, true)]
    [InlineData(66, 192, 31, true)]
    [InlineData(66, 224, 41, false)]
    [InlineData(77, 0, 40, false)]
    [InlineData(66, 240, 11, false)]
    [Trait("SafetyScope", "true"), Trait("UseCase", "SC-64"), Trait("TestLevel", "Unit")]
    public void OnlySupportedConstrainedBaselineSps_IsACandidate(byte profile, byte flags, byte level, bool expected)
    {
        byte[] sps = [0, 0, 0, 1, 0x67, profile, flags, level, 0x80];
        Assert.Equal(expected, (bool)Profile.GetMethod("CanPassthrough")!.Invoke(null, [sps])!);
    }
}
