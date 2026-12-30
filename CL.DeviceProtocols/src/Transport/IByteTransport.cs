using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Transport;

/// <summary>
/// A byte pipe to a stick, whatever protocol it speaks: a serial port, a TCP bridge (ser2net, ESPHome) or a test double. One loop reads
/// from it, and writes happen under a lock, so implementations need no locking of their own.
/// </summary>
public interface IByteTransport : IAsyncDisposable
{
    /// <summary>Where the transport connects to, for logs (port name or host:port).</summary>
    string Name { get; }

    /// <summary>Whether the transport is open.</summary>
    bool IsOpen { get; }

    /// <summary>Opens the connection.</summary>
    Task<Result> OpenAsync(CancellationToken cancellationToken = default);

    /// <summary>Closes the connection. A pending <see cref="ReadAsync"/> then returns 0 or throws.</summary>
    Task CloseAsync();

    /// <summary>Writes all bytes.</summary>
    ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default);

    /// <summary>Reads at least one byte, or returns 0 when the connection was closed.</summary>
    ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default);
}
