using SmartPool.Infrastructure.Cameras;

namespace SmartPool.UnitTests.Features.SafetyMonitoring;

public sealed class CameraProcessInputTests
{
    private static readonly Type InputType=typeof(CameraService).Assembly.GetType("SmartPool.Infrastructure.Cameras.CameraProcessInput")!;
    private static object Open(Stream output,CancellationToken token=default)=>Activator.CreateInstance(InputType,output,token)!;
    private static Task Write(object input,byte[] data,CancellationToken token=default)=>
        ((ValueTask)InputType.GetMethod("WriteAsync")!.Invoke(input,[new ReadOnlyMemory<byte>(data),token])!).AsTask();

    [Fact]
    [Trait("SafetyScope","true"),Trait("UseCase","SC-64"),Trait("TestLevel","Unit")]
    public async Task FrameAcknowledgements_PreserveByteOrder()
    {
        using var output=new MemoryStream();var input=Open(output);await using var owner=(IAsyncDisposable)input;
        byte[] first=Enumerable.Repeat((byte)19,80000).ToArray(),second=Enumerable.Repeat((byte)71,100000).ToArray();
        var a=Write(input,first);var b=Write(input,second);await Task.WhenAll(a,b);
        Assert.Equal(first.Concat(second),output.ToArray());
    }

    [Fact]
    [Trait("SafetyScope","true"),Trait("UseCase","SC-64"),Trait("TestLevel","Unit")]
    public async Task FailedPipeWrite_ReachesCaller()
    {
        using var output=new BrokenInput();var input=Open(output);await using var owner=(IAsyncDisposable)input;
        await Assert.ThrowsAsync<IOException>(()=>Write(input,[1,2,3]).WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    [Trait("SafetyScope","true"),Trait("UseCase","SC-64"),Trait("TestLevel","Unit")]
    public async Task CallerCancellation_DoesNotWaitForBlockedOperatingSystemWrite()
    {
        using var output=new BlockedInput();using var stop=new CancellationTokenSource();var input=Open(output,stop.Token);
        try
        {
            var write=Write(input,[1,2,3],stop.Token);
            await output.Entered.Task.WaitAsync(TimeSpan.FromSeconds(2));stop.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>write.WaitAsync(TimeSpan.FromSeconds(2)));
        }
        finally
        {
            output.Release.Set();await ((IAsyncDisposable)input).DisposeAsync();
        }
    }

    private sealed class BrokenInput : MemoryStream
    {
        public override void Write(ReadOnlySpan<byte> buffer)=>throw new IOException("Simulated closed process input.");
    }
    private sealed class BlockedInput : MemoryStream
    {
        public TaskCompletionSource Entered {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ManualResetEventSlim Release {get;}=new();
        public override void Write(ReadOnlySpan<byte> buffer){Entered.TrySetResult();Release.Wait();base.Write(buffer);}
        protected override void Dispose(bool disposing){if(disposing)Release.Dispose();base.Dispose(disposing);}
    }
}
