using System.Threading.Channels;

namespace CL.DeviceProtocols.Protocols.ZWave.Serial.Host;

/// <summary>
/// Receives every incoming data frame that matches a predicate, in order, until disposed. Matching frames are
/// consumed: they do not reach other subscriptions or <see cref="SerialApiHost.Unsolicited"/>.
/// </summary>
public sealed class MessageSubscription : IDisposable
{
    private readonly SerialApiHost _owner;
    private readonly Channel<SerialMessage> _channel = Channel.CreateUnbounded<SerialMessage>(new UnboundedChannelOptions { SingleReader = true });

    internal MessageSubscription(SerialApiHost owner, Func<SerialMessage, bool> predicate)
    {
        _owner = owner;
        Predicate = predicate;
    }

    internal Func<SerialMessage, bool> Predicate { get; }

    internal bool TryDeliver(SerialMessage message) => _channel.Writer.TryWrite(message);

    /// <summary>Waits for the next matching frame. Returns null when <paramref name="timeout"/> passes first.</summary>
    public async ValueTask<SerialMessage?> ReadAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        if (_channel.Reader.TryRead(out var ready)) return ready;
        using var timeoutCts = new CancellationTokenSource(timeout, _owner.Time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);
        try
        {
            return await _channel.Reader.ReadAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (ChannelClosedException)
        {
            return null;
        }
    }

    /// <summary>Stops the subscription.</summary>
    public void Dispose()
    {
        _owner.Unsubscribe(this);
        _channel.Writer.TryComplete();
    }
}
