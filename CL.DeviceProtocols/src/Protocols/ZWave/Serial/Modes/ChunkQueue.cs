using System.Threading.Channels;

namespace CL.DeviceProtocols.Protocols.ZWave.Serial.Modes;

/// <summary>
/// Everything the bootloader or command line sends from the moment it was created, in order. Create it before sending
/// what the answer is awaited for.
/// </summary>
internal sealed class ChunkQueue<T>(TimeProvider time, Action<ChunkQueue<T>> onDispose) : IDisposable where T : class
{
    private readonly Channel<T> _channel = Channel.CreateUnbounded<T>();

    /// <summary>Whether the connection was closed.</summary>
    public bool IsClosed { get; private set; }

    public void Add(T chunk) => _channel.Writer.TryWrite(chunk);

    public void Close()
    {
        IsClosed = true;
        _channel.Writer.TryComplete();
    }

    /// <summary>
    /// The next chunk that <paramref name="select"/> turns into a result; the chunks before it are dropped. Null after
    /// <paramref name="timeout"/> or when the connection was closed.
    /// </summary>
    public async Task<TResult?> WaitAsync<TResult>(Func<T, TResult?> select, TimeSpan timeout, CancellationToken ct) where TResult : class
    {
        using var expired = new CancellationTokenSource(timeout, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, expired.Token);
        try
        {
            while (true)
            {
                var chunk = await _channel.Reader.ReadAsync(linked.Token).ConfigureAwait(false);
                if (select(chunk) is { } result) return result;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
        catch (ChannelClosedException)
        {
            return null;
        }
    }

    /// <summary>Drops what is queued. Returns true when <paramref name="predicate"/> matched one of the dropped chunks.</summary>
    public bool Drain(Func<T, bool> predicate)
    {
        var hit = false;
        while (_channel.Reader.TryRead(out var chunk)) hit |= predicate(chunk);
        return hit;
    }

    public void Dispose()
    {
        onDispose(this);
        _channel.Writer.TryComplete();
    }
}
