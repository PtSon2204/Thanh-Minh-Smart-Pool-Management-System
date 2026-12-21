using System.Threading.Channels;

namespace SmartPool.Infrastructure.Cameras;

// Acknowledge complete writes in FIFO order, without occupying ThreadPool threads
// while Windows waits for FFmpeg to read its synchronous redirected input pipe.
internal sealed class CameraProcessInput : IAsyncDisposable
{
    private sealed record Write(ReadOnlyMemory<byte> Bytes, TaskCompletionSource Completion);
    private readonly Channel<Write> queue = Channel.CreateBounded<Write>(new BoundedChannelOptions(1) { SingleReader = true });
    private readonly Task writing;

    public CameraProcessInput(Stream output, CancellationToken token)
        => writing = Task.Factory.StartNew(() => Pump(output, token), CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);

    public async ValueTask WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken token)
    {
        var write = new Write(bytes, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        await queue.Writer.WriteAsync(write, token);
        await write.Completion.Task.WaitAsync(token);
    }

    private void Pump(Stream output, CancellationToken token)
    {
        Exception? failure = null;
        try
        {
            while (queue.Reader.WaitToReadAsync(token).AsTask().GetAwaiter().GetResult())
            {
                while (queue.Reader.TryRead(out var write))
                {
                    try
                    {
                        output.Write(write.Bytes.Span);
                        output.Flush();
                        write.Completion.TrySetResult();
                    }
                    catch (Exception exception)
                    {
                        write.Completion.TrySetException(exception);
                        throw;
                    }
                }
            }
        }
        catch (Exception exception) { failure = exception; }
        finally
        {
            queue.Writer.TryComplete(failure);
            while (queue.Reader.TryRead(out var pending))
                pending.Completion.TrySetException(failure ?? new IOException("Camera process input closed."));
        }
    }

    // The owner kills the process first, releasing any blocked OS write.
    public async ValueTask DisposeAsync()
    {
        queue.Writer.TryComplete();
        try { await writing.WaitAsync(TimeSpan.FromSeconds(2)); } catch (Exception) { }
    }
}
