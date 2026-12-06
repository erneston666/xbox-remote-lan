using System.Buffers.Binary;
using System.IO;
using System.IO.Pipes;
using System.Threading.Channels;

namespace XboxRemoteLAN;

// Optional, current-user-only handoff to a separate GPU decoder.
internal sealed class EncodedVideoPipe : IAsyncDisposable
{
    private const string Name = "XboxRemoteLAN.Video";
    private const int MaximumFrameBytes = 4 * 1024 * 1024;
    private readonly CancellationTokenSource cancellation = new();
    private readonly Channel<Frame> frames = Channel.CreateBounded<Frame>(new BoundedChannelOptions(4)
    {
        SingleReader = true,
        SingleWriter = true
    });
    private readonly Task pump;
    private volatile bool connected;
    private int connectionVersion;
    private bool waitingForKey = true;
    private uint sequence;

    private sealed record Frame(uint Sequence, uint Timestamp, bool Key, byte[] Data);

    public EncodedVideoPipe() => pump = PumpAsync(cancellation.Token);

    public bool Connected => connected;
    public int ConnectionVersion => Volatile.Read(ref connectionVersion);

    public void Push(uint timestamp, bool key, string payload)
    {
        if (!connected || payload.Length > ((MaximumFrameBytes + 2) / 3) * 4)
            return;
        uint nextSequence = unchecked(++sequence);
        if (waitingForKey && !key)
            return;
        var data = Convert.FromBase64String(payload);
        if (data.Length == 0 || data.Length > MaximumFrameBytes ||
            !frames.Writer.TryWrite(new(nextSequence, timestamp, key, data)))
        {
            waitingForKey = true;
            return;
        }
        waitingForKey = false;
    }

    public void RequireKey() => waitingForKey = true;

    private async Task PumpAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(Name, PipeDirection.Out, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
                Interlocked.Increment(ref connectionVersion);
                connected = true;
                var header = new byte[16];
                await foreach (var frame in frames.Reader.ReadAllAsync(token).ConfigureAwait(false))
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(header, (uint)frame.Data.Length);
                    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), frame.Sequence);
                    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8), frame.Timestamp);
                    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12), frame.Key ? 1u : 0u);
                    await pipe.WriteAsync(header, token).ConfigureAwait(false);
                    await pipe.WriteAsync(frame.Data, token).ConfigureAwait(false);
                }
            }
            catch (IOException) when (!token.IsCancellationRequested)
            {
                connected = false;
                await Task.Delay(250, token).ConfigureAwait(false);
            }
            finally
            {
                connected = false;
                while (frames.Reader.TryRead(out _)) { }
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await cancellation.CancelAsync();
        frames.Writer.TryComplete();
        try { await pump; }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning("The encoded video pipe could not be closed cleanly.");
        }
        finally { cancellation.Dispose(); }
    }
}
