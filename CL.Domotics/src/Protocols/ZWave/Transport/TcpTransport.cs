using System.Net.Sockets;
using CodeLogic.Core.Results;

namespace CL.Domotics.Protocols.ZWave.Transport;

/// <summary>A Z-Wave controller behind a TCP serial bridge (ser2net, ESPHome, a network stick).</summary>
/// <remarks>Ported from zwave-js <c>serial/src/serialport/NodeSocket.ts</c>.</remarks>
/// <param name="host">Host name or address.</param>
/// <param name="port">TCP port.</param>
public sealed class TcpTransport(string host, int port) : IZWaveTransport
{
    private TcpClient? _client;
    private NetworkStream? _stream;

    /// <inheritdoc/>
    public string Name => $"{host}:{port}";

    /// <inheritdoc/>
    public bool IsOpen => _client?.Connected == true;

    /// <inheritdoc/>
    public async Task<Result> OpenAsync(CancellationToken cancellationToken = default)
    {
        var client = new TcpClient { NoDelay = true };
        try
        {
            await client.ConnectAsync(host, port, cancellationToken).ConfigureAwait(false);
            _client = client;
            _stream = client.GetStream();
            return Result.Success();
        }
        catch (Exception ex) when (ex is SocketException or IOException or OperationCanceledException)
        {
            client.Dispose();
            return Error.Unavailable(DomoticsErrors.OpenFailed, $"Could not connect to {Name}.", ex.Message);
        }
    }

    /// <inheritdoc/>
    public Task CloseAsync()
    {
        _stream?.Dispose();
        _client?.Dispose();
        _stream = null;
        _client = null;
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default) =>
        (_stream ?? throw new InvalidOperationException("The connection is not open.")).WriteAsync(data, cancellationToken);

    /// <inheritdoc/>
    public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var stream = _stream;
        if (stream is null) return 0;
        try
        {
            return await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException)
        {
            return 0;
        }
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync() => await CloseAsync().ConfigureAwait(false);
}
