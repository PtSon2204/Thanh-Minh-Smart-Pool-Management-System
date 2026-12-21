using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;
using SmartPool.Infrastructure.Cameras;
using SmartPool.Infrastructure.SafetyMonitoring;

namespace SmartPool.IntegrationTests.ManageEquipments;

public sealed partial class CameraStreamEquipmentTests
{
    [CameraFact]
    [Trait("SafetyScope", "true"), Trait("UseCase", "SC-64"), Trait("TestLevel", "Integration")]
    public async Task H2641080p_HighAndLegacyReceivers_UseSeparateSourcesAndShareRtsp()
    {
        var ffmpeg=CameraTestEnvironment.GetRequiredFfmpeg();
        await using var rtsp=await LocalRtspCamera.StartAsync(ffmpeg,width:1920,height:1080);
        var options=Options.Create(new CameraOptions{FfmpegPath=ffmpeg,AllowedEndpoints=[new(){Host="127.0.0.1",Port=rtsp.Port}]});
        await using var cameras=new CameraService(new CameraAddressPolicy(options),new CameraFrameDecoder(options),new EphemeralDataProtectionProvider(),options,TimeProvider.System,NullLogger<CameraService>.Instance);
        var id=Guid.NewGuid();
        await using(var registration=await cameras.PrepareAsync(new(){StreamUrl=rtsp.Url},default)){registration.Publish(id);registration.Confirm();}
        Assert.EndsWith("28",cameras.GetStatus(id).H264ProfileLevelId);
        await using var decoded=new CameraFrameSource(cameras,options);
        using var streams=new CameraStreamService(cameras,options,decodedFrames:decoded);
        await streams.StartAsync(default);
        using var high=Peer(";max-recv-level=e028");using var legacy=Peer("");
        var highFrames=0;var legacyFrames=0;
        high.OnVideoFrameReceived+=(_,_,_,_)=>Interlocked.Increment(ref highFrames);
        legacy.OnVideoFrameReceived+=(_,_,_,_)=>Interlocked.Increment(ref legacyFrames);
        var highOffer=high.createOffer(new RTCOfferOptions{X_WaitForIceGatheringToComplete=true});await high.setLocalDescription(highOffer);
        var highView=await streams.OpenAsync(id,"high",new("offer",highOffer.sdp),default);
        var lowOffer=legacy.createOffer(new RTCOfferOptions{X_WaitForIceGatheringToComplete=true});await legacy.setLocalDescription(lowOffer);
        var lowView=await streams.OpenAsync(id,"legacy",new("offer",lowOffer.sdp),default);
        try{
            Assert.Equal(SetDescriptionResultEnum.OK,high.setRemoteDescription(new RTCSessionDescriptionInit{type=RTCSdpType.answer,sdp=highView.Sdp}));
            Assert.Equal(SetDescriptionResultEnum.OK,legacy.setRemoteDescription(new RTCSessionDescriptionInit{type=RTCSdpType.answer,sdp=lowView.Sdp}));
            var deadline=DateTime.UtcNow.AddSeconds(20);
            while((highFrames<8||legacyFrames<8)&&DateTime.UtcNow<deadline)await Task.Delay(25);
            Assert.True(highFrames>=8&&legacyFrames>=8,$"High={highFrames}, legacy={legacyFrames}");
            Assert.False((await streams.GetStatusAsync(id,highView.ViewId,"high",default)).Transcoding);
            Assert.True((await streams.GetStatusAsync(id,lowView.ViewId,"legacy",default)).Transcoding);
            Assert.Equal(1,rtsp.AcceptedConnections);
            await streams.CloseAsync(id,highView.ViewId,"high");
            var before=legacyFrames;deadline=DateTime.UtcNow.AddSeconds(4);
            while(legacyFrames<before+8&&DateTime.UtcNow<deadline)await Task.Delay(25);
            Assert.True(legacyFrames>=before+8,"Closing passthrough must preserve the legacy viewer.");
        }finally{await streams.CloseAsync(id,highView.ViewId,"high");await streams.CloseAsync(id,lowView.ViewId,"legacy");await streams.StopAsync(default);}
    }

    private static RTCPeerConnection Peer(string receiveLimit)
    {
        var peer=new RTCPeerConnection(new RTCConfiguration{X_ICEIncludeAllInterfaceAddresses=true,X_GatherTimeoutMs=10000});
        peer.addTrack(new MediaStreamTrack(new VideoFormat(VideoCodecsEnum.H264,96,90000,"packetization-mode=1;profile-level-id=42e01f;level-asymmetry-allowed=1"+receiveLimit),MediaStreamStatusEnum.RecvOnly));
        return peer;
    }
}
