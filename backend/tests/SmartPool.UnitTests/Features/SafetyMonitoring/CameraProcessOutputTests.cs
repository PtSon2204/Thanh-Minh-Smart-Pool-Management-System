using System.Reflection;
using SmartPool.Infrastructure.Cameras;

namespace SmartPool.UnitTests.Features.SafetyMonitoring;

public sealed class CameraProcessOutputTests
{
    private static readonly Type OutputType = typeof(CameraService).Assembly.GetType("SmartPool.Infrastructure.Cameras.CameraProcessOutput")!;
    private static (IAsyncDisposable Owner, Stream Stream) Open(Stream input, CancellationToken ct = default)
    {
        var owner=Activator.CreateInstance(OutputType,input,ct)!;
        return ((IAsyncDisposable)owner,(Stream)OutputType.GetProperty("Stream")!.GetValue(owner)!);
    }

    [Fact]
    [Trait("SafetyScope", "true"), Trait("UseCase", "SC-64"), Trait("TestLevel", "Unit")]
    public async Task RedirectedBytes_ArePreservedAcrossBackpressureBoundaries()
    {
        var expected=Enumerable.Range(0,512*1024).Select(i=>(byte)(i%251)).ToArray();
        using var input=new MemoryStream(expected);
        var reader=Open(input);await using var owner=reader.Owner;
        using var actual=new MemoryStream();await reader.Stream.CopyToAsync(actual);
        Assert.Equal(expected,actual.ToArray());
    }

    [Fact]
    [Trait("SafetyScope", "true"), Trait("UseCase", "SC-64"), Trait("TestLevel", "Unit")]
    public async Task SlowConsumer_IsBounded_AndCancellationReleasesBlockedWriter()
    {
        using var input=new MemoryStream(new byte[1024*1024]);using var stop=new CancellationTokenSource();
        var reader=Open(input,stop.Token);
        try
        {
            var deadline=DateTime.UtcNow.AddSeconds(2);
            while(input.Position<64*1024&&DateTime.UtcNow<deadline)await Task.Delay(10);
            Assert.InRange(input.Position,64*1024,128*1024);
        }
        finally
        {
            stop.Cancel();await reader.Owner.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
        }
    }

    [Fact]
    [Trait("SafetyScope", "true"), Trait("UseCase", "SC-64"), Trait("TestLevel", "Unit")]
    public async Task ProcessReadFailure_PropagatesToConsumer()
    {
        using var input=new BrokenOutput();var reader=Open(input);await using var owner=reader.Owner;
        await Assert.ThrowsAsync<IOException>(()=>reader.Stream.CopyToAsync(Stream.Null));
    }

    private sealed class BrokenOutput : MemoryStream
    {
        public override int Read(Span<byte> buffer)=>throw new IOException("Simulated process pipe failure.");
    }
}
