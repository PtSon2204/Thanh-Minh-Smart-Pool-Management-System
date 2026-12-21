using System.IO.Pipelines;

namespace SmartPool.Infrastructure.Cameras;

// Process redirection uses synchronous pipes on Windows. Waiting for those reads
// on the shared ThreadPool can starve RTP/decoder continuations with many cameras.
// One dedicated reader per output keeps the wait off that pool. The pipe remains
// bounded: a slow consumer applies backpressure rather than accumulating frames.
internal sealed class CameraProcessOutput : IAsyncDisposable
{
    private readonly Pipe pipe = new(new PipeOptions(pauseWriterThreshold: 64 * 1024,
        resumeWriterThreshold: 32 * 1024, useSynchronizationContext: false));
    private readonly Task reading;
    public Stream Stream { get; }

    public CameraProcessOutput(Stream input, CancellationToken token)
    {
        Stream = pipe.Reader.AsStream(leaveOpen: true);
        reading = Task.Factory.StartNew(() => Pump(input, token), CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    private void Pump(Stream input, CancellationToken token)
    {
        Exception? error = null;
        try
        {
            while (!token.IsCancellationRequested)
            {
                var buffer = pipe.Writer.GetMemory(16 * 1024);
                var count = input.Read(buffer.Span);
                if (count == 0) break;
                pipe.Writer.Advance(count);
                var flush = pipe.Writer.FlushAsync(token);
                var flushed = flush.IsCompletedSuccessfully ? flush.Result : flush.AsTask().GetAwaiter().GetResult();
                if (flushed.IsCanceled || flushed.IsCompleted) break;
            }
        }
        catch (Exception exception) { if (!token.IsCancellationRequested) error = exception; }
        finally { pipe.Writer.Complete(error); }
    }

    // The owning source kills its process before disposing the redirected outputs,
    // which releases a synchronous read even when the encoder stopped producing.
    public async ValueTask DisposeAsync()
    {
        await pipe.Reader.CompleteAsync();
        await Stream.DisposeAsync();
        try { await reading.WaitAsync(TimeSpan.FromSeconds(2)); } catch (Exception) { }
    }
}
