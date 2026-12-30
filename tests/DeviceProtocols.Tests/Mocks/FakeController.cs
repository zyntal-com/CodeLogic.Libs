using System.Threading.Channels;
using CL.DeviceProtocols.Protocols.ZWave.Serial;
using CL.DeviceProtocols.Transport;
using CodeLogic.Core.Results;

namespace DeviceProtocols.Tests.Mocks;

/// <summary>
/// An in-memory controller for host tests. It reads the host's frames, answers headers as told
/// (<see cref="HeaderReplies"/>, default ACK), and runs <see cref="OnRequest"/> for each data frame so a test can
/// send responses and callbacks. Everything the host writes is recorded in <see cref="Written"/>.
/// </summary>
internal sealed class FakeController : IByteTransport
{
    private readonly Channel<byte[]> _toHost = Channel.CreateUnbounded<byte[]>();
    private readonly SerialFrameParser _parser = new();
    private readonly Lock _gate = new();
    private bool _open;

    public string Name => "fake";
    public bool IsOpen => _open;

    /// <summary>Headers to answer the next data frames with; ACK when empty. Use (byte)0 for "no answer".</summary>
    public Queue<byte> HeaderReplies { get; } = new();

    /// <summary>Called for every data frame from the host (after the header reply).</summary>
    public Func<SerialMessage, FakeController, Task>? OnRequest { get; set; }

    /// <summary>Every write from the host, in order.</summary>
    public RecordedList<byte[]> Written { get; } = [];

    /// <summary>Data frames from the host, parsed.</summary>
    public RecordedList<SerialMessage> Requests { get; } = [];

    /// <summary>Single-byte headers the host sent (ACK/NAK).</summary>
    public RecordedList<byte> HostHeaders { get; } = [];

    public Task<Result> OpenAsync(CancellationToken cancellationToken = default)
    {
        _open = true;
        return Task.FromResult(Result.Success());
    }

    public Task CloseAsync()
    {
        _open = false;
        _toHost.Writer.TryComplete();
        return Task.CompletedTask;
    }

    /// <summary>Simulates the device disappearing.</summary>
    public void Unplug() => _toHost.Writer.TryComplete();

    public async ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<SerialFrame> frames;
        lock (_gate)
        {
            Written.Add(data.ToArray());
            frames = _parser.Push(data.Span);
        }
        foreach (var frame in frames)
        {
            if (frame.Kind != SerialFrameKind.Data)
            {
                lock (_gate) HostHeaders.Add(frame.Bytes.Span[0]);
                continue;
            }
            var msg = SerialMessage.Parse(frame.Bytes.Span).ValueOrThrow();
            byte reply;
            lock (_gate)
            {
                Requests.Add(msg);
                reply = HeaderReplies.Count > 0 ? HeaderReplies.Dequeue() : (byte)SerialFrameHeader.Ack;
            }
            if (reply != 0) Send([reply]);
            if (reply == (byte)SerialFrameHeader.Ack && OnRequest is { } handler)
            {
                // Answer from another task, like a real controller would, so the host's write returns first.
                _ = Task.Run(() => handler(msg, this), CancellationToken.None);
            }
        }
        await Task.CompletedTask;
    }

    public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        try
        {
            var chunk = await _toHost.Reader.ReadAsync(cancellationToken);
            chunk.CopyTo(buffer);
            return chunk.Length;
        }
        catch (ChannelClosedException)
        {
            return 0;
        }
    }

    /// <summary>Sends raw bytes to the host.</summary>
    public void Send(byte[] bytes) => _toHost.Writer.TryWrite(bytes);

    /// <summary>Sends a data frame to the host.</summary>
    public void Send(SerialMessage message) => Send(message.Serialize().ValueOrThrow());

    public void SendResponse(FunctionType function, params byte[] payload) => Send(new SerialMessage(MessageType.Response, function, payload));

    public void SendRequest(FunctionType function, params byte[] payload) => Send(new SerialMessage(MessageType.Request, function, payload));

    public ValueTask DisposeAsync() => new(CloseAsync());
}
