using System.IO.Ports;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Transport;

/// <summary>
/// A stick on a serial port: 8N1, with DTR and RTS off unless the flow control needs them. Reads go through
/// <see cref="SerialPort.BaseStream"/>, not the <c>DataReceived</c> event, so one read loop sees the bytes in order.
/// </summary>
/// <remarks>Ported from zwave-js <c>serial/src/serialport/NodeSerialPort.ts</c>.</remarks>
/// <param name="portName">The port, e.g. <c>COM3</c> or <c>/dev/ttyUSB0</c>.</param>
/// <param name="baudRate">The baud rate; 115200 for every Z-Wave stick and for most others.</param>
/// <param name="hardwareFlowControl">Whether the stick uses RTS and CTS.</param>
public sealed class SerialPortTransport(string portName, int baudRate = 115200, bool hardwareFlowControl = false) : IByteTransport
{
    private SerialPort? _port;
    private Stream? _stream;

    /// <inheritdoc/>
    public string Name => portName;

    /// <inheritdoc/>
    public bool IsOpen => _port?.IsOpen == true;

    /// <inheritdoc/>
    public Task<Result> OpenAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var port = new SerialPort(portName, baudRate, Parity.None, 8, StopBits.One)
            {
                Handshake = hardwareFlowControl ? Handshake.RequestToSend : Handshake.None,
                DtrEnable = false,
                ReadTimeout = SerialPort.InfiniteTimeout,
                WriteTimeout = 2000,
            };
            if (!hardwareFlowControl) port.RtsEnable = false; // with flow control the port sets it itself
            port.Open();
            port.DiscardInBuffer();
            _port = port;
            _stream = port.BaseStream;
            return Task.FromResult(Result.Success());
        }
        catch (UnauthorizedAccessException ex)
        {
            return Task.FromResult<Result>(Error.Unavailable(DeviceProtocolsErrors.OpenFailed, OperatingSystem.IsWindows()
                ? $"Another program is using {portName}. Close it, and try again." : $"{portName} may not be opened. Add the user to the group \"dialout\", and sign in again.", ex.Message));
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException)
        {
            return Task.FromResult<Result>(Error.Unavailable(DeviceProtocolsErrors.OpenFailed, $"Could not open serial port {portName}.", ex.Message));
        }
    }

    /// <inheritdoc/>
    public Task CloseAsync()
    {
        var port = _port;
        _port = null;
        _stream = null;
        if (port is not null)
        {
            try { port.Close(); }
            catch (IOException) { /* the device is gone already */ }
            port.Dispose();
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default) =>
        (_stream ?? throw new InvalidOperationException("The serial port is not open.")).WriteAsync(data, cancellationToken);

    /// <inheritdoc/>
    public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var stream = _stream;
        if (stream is null) return 0;
        try
        {
            return await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            return 0;
        }
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync() => await CloseAsync().ConfigureAwait(false);
}
