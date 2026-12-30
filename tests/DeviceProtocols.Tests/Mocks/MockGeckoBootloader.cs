using System.Text;
using System.Threading.Channels;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Serial;
using CL.DeviceProtocols.Transport;
using CodeLogic.Core.Results;

namespace DeviceProtocols.Tests.Mocks;

/// <summary>What goes wrong with an XMODEM block.</summary>
internal enum XModemFault
{
    None,
    /// <summary>One byte of the block is lost on the way.</summary>
    DropHostByte,
    /// <summary>The bootloader accepts the block, but its ACK is lost.</summary>
    DropAck,
    /// <summary>The bootloader accepts the block, but its ACK and the next NAK are lost.</summary>
    DropAckAndNak,
    /// <summary>The ACK comes late.</summary>
    DelayAck,
    /// <summary>The bootloader aborts with "block error".</summary>
    AbortBlock,
    /// <summary>The bootloader aborts with "file error".</summary>
    AbortFile,
    /// <summary>The connection breaks.</summary>
    Unplug,
}

/// <summary>
/// A 700-series stick with a Serial API (or end device command line) application and a standalone Gecko bootloader with an
/// XMODEM-CRC receiver. Like the real one, the bootloader overwrites the application as soon as it accepts the first block.
/// Its timeouts are the real ones divided by <see cref="Scale"/>. Can be opened again after it was closed.
/// </summary>
/// <remarks>Ported from zwave-js <c>test/mockGeckoBootloader.ts</c>, with a small Serial API added.</remarks>
internal sealed class MockGeckoBootloader : IByteTransport
{
    public const int Scale = 10;
    private const int PacketSize = 133;
    private static readonly TimeSpan CInterval = TimeSpan.FromMilliseconds(1000 / Scale);
    private static readonly TimeSpan PacketTimeout = TimeSpan.FromMilliseconds(3000 / Scale);

    private readonly CancellationTokenSource _destroyed = new();
    private readonly Lock _gate = new();
    private readonly SerialFrameParser _frames = new();
    private readonly Dictionary<int, int> _attempts = [];
    private readonly List<byte> _image = [];
    private Channel<byte[]> _toHost = Channel.CreateUnbounded<byte[]>();
    private Channel<byte> _rx = Channel.CreateUnbounded<byte>();
    private bool _open;
    private bool _running;
    private string _cliInput = "";

    // ── Options ──
    public bool Cli { get; init; }
    public bool IgnoreCancel { get; init; }
    public bool NoStartedMessage { get; init; }
    public bool IgnoresEnterBootloader { get; init; }
    public bool NewImageIsBroken { get; init; }
    /// <summary>The port disappears when the module changes between application and bootloader, as with native USB.</summary>
    public bool ReenumeratesOnReset { get; init; }
    /// <summary>Splits everything the bootloader sends into chunks of this many bytes.</summary>
    public int? ChunkSize { get; init; }
    public string Menu { get; init; } = "1. upload gbl\r\n2. run\r\n3. ebl info\r\n";
    public Version Sdk { get; init; } = new(7, 19, 1);
    public Func<(int Block, int Attempt, int Upload), (XModemFault Fault, byte Code)>? Fault { get; init; }

    // ── State ──
    public bool InBootloader { get; set; }
    public bool AppValid { get; set; } = true;
    public int AcceptedBlocks { get; private set; }
    public int Uploads { get; private set; }
    public int CompletedUploads { get; private set; }
    public int Opened { get; private set; }
    public bool Writing16BitNodeIds { get; private set; }
    /// <summary>The image of the last upload, padding included.</summary>
    public byte[] Image { get { lock (_gate) return [.. _image]; } }
    public RecordedList<SerialMessage> Requests { get; } = [];
    public RecordedList<byte[]> Written { get; } = [];
    public List<ushort> NodeIds { get; } = [1, 2, 5];

    /// <summary>Starts in the middle of an upload that another program began.</summary>
    public void StartInUpload()
    {
        InBootloader = true;
        _running = true;
        _ = Task.Run(async () =>
        {
            await UploadAsync();
            PrintMenu();
            _running = false;
            await RunAsync();
        });
    }

    // ── Transport ──

    public string Name => "mock-stick";
    public bool IsOpen => _open;

    public Task<Result> OpenAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate) _toHost = Channel.CreateUnbounded<byte[]>();
        _open = true;
        Opened++;
        return Task.FromResult(Result.Success());
    }

    public Task CloseAsync()
    {
        _open = false;
        Unplug();
        return Task.CompletedTask;
    }

    public void Unplug()
    {
        lock (_gate) _toHost.Writer.TryComplete();
    }

    public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        ChannelReader<byte[]> reader;
        lock (_gate) reader = _toHost.Reader;
        try
        {
            var chunk = await reader.ReadAsync(cancellationToken);
            chunk.CopyTo(buffer);
            return chunk.Length;
        }
        catch (ChannelClosedException)
        {
            return 0;
        }
    }

    public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
    {
        lock (_gate) Written.Add(data.ToArray());
        if (InBootloader)
        {
            // Looked at first: the last byte may start the application, which ends the loop.
            var idle = !_running;
            foreach (var b in data.Span) _rx.Writer.TryWrite(b);
            // Like the real one, it prints its menu once for what was sent, not once more for having been asked.
            if (idle) _ = Task.Run(() => RunAsync(printMenu: false), CancellationToken.None);
        }
        else if (Cli)
        {
            HandleCli(Encoding.ASCII.GetString(data.Span));
        }
        else
        {
            foreach (var frame in _frames.Push(data.Span))
                if (frame.Kind == SerialFrameKind.Data) HandleSerialApi(SerialMessage.Parse(frame.Bytes.Span).ValueOrThrow());
        }
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync() => new(CloseAsync());

    public void Destroy()
    {
        _destroyed.Cancel();
        Unplug();
    }

    public void Send(params byte[] bytes)
    {
        if (_destroyed.IsCancellationRequested) return;
        lock (_gate) _toHost.Writer.TryWrite(bytes);
    }

    private void Print(string text)
    {
        var bytes = Encoding.ASCII.GetBytes(text);
        foreach (var chunk in bytes.Chunk(ChunkSize ?? bytes.Length)) Send(chunk);
    }

    private async Task ReenumerateAsync()
    {
        if (!ReenumeratesOnReset) return;
        Unplug();
        await Task.Delay(100);
    }

    // ── Applications ──

    private void HandleSerialApi(SerialMessage msg)
    {
        lock (_gate) Requests.Add(msg);
        Send(0x06);
        if (msg.Function == FunctionType.EnterBootloader)
        {
            if (IgnoresEnterBootloader) return;
            Writing16BitNodeIds = false;
            StartBootloader();
            return;
        }
        byte[] ownId = Writing16BitNodeIds ? [0, 1] : [1];
        byte[]? response = msg.Function switch
        {
            FunctionType.GetSerialApiCapabilities => [1, 0, 0, 1, 0, 2, 0, 3, .. Mask(32,
                [.. Enum.GetValues<FunctionType>().Where(f => f is FunctionType.GetSerialApiCapabilities or FunctionType.GetControllerVersion
                    or FunctionType.GetProtocolVersion or FunctionType.GetControllerId or FunctionType.GetControllerCapabilities
                    or FunctionType.GetSerialApiInitData or FunctionType.SerialApiSetup or FunctionType.NvmOperations).Select(f => (int)f)])],
            FunctionType.GetControllerVersion => [.. "Z-Wave 7.19"u8, 0, 1],
            FunctionType.GetProtocolVersion => [0, (byte)Sdk.Major, (byte)Sdk.Minor, (byte)Sdk.Build],
            FunctionType.GetControllerId => [0xC0, 0xFF, 0xEE, 0x01, .. ownId],
            FunctionType.GetControllerCapabilities => [0x1C],
            FunctionType.GetSerialApiInitData => [10, 0x08, 29, .. Mask(29, [.. NodeIds.Select(n => (int)n)]), 7, 0],
            FunctionType.SerialApiSetup => Setup(msg.Payload.Span),
            _ => null,
        };
        if (response is not null) Send(new SerialMessage(MessageType.Response, msg.Function, response).Serialize().ValueOrThrow());
    }

    private byte[] Setup(ReadOnlySpan<byte> payload)
    {
        // Only SetNodeIdType (0x80) is supported, besides asking for what is supported.
        if (payload[0] == 0x01) return [0x01, 0x80, .. Mask(32, [0x80])];
        if (payload[0] != 0x80) return [0x00];
        Writing16BitNodeIds = payload[1] == 0x02;
        return [0x80, 0x01];
    }

    private static byte[] Mask(int length, int[] values)
    {
        var mask = new byte[length];
        foreach (var v in values) mask[(v - 1) / 8] |= (byte)(1 << ((v - 1) % 8));
        return mask;
    }

    private void HandleCli(string text)
    {
        if (text == "\x15") { Send(0x15); return; }
        if (text == "\n") { Print("\r\n> "); return; }
        _cliInput += text;
        int end;
        while ((end = _cliInput.IndexOf("\r\n", StringComparison.Ordinal)) >= 0)
        {
            var command = _cliInput[..end].Trim();
            _cliInput = _cliInput[(end + 2)..];
            switch (command)
            {
                case "help":
                    Print("help\r\n  set_region                    Set the region\r\n                                [string] <region>\r\n  bootloader                    Restart into bootloader\r\n> ");
                    break;
                case "bootloader":
                    Print("bootloader\r\n[I] Rebooting into bootloader\r\n> ");
                    StartBootloader();
                    return;
                default:
                    Print($"{command}\r\n[I] ok\r\n> ");
                    break;
            }
        }
    }

    private async Task StartApplicationAsync()
    {
        InBootloader = false;
        _running = false;
        _rx = Channel.CreateUnbounded<byte>();
        await ReenumerateAsync();
        await Task.Delay(10);
        if (Cli) Print("\r\n> ");
        else if (!NoStartedMessage) Send(new SerialMessage(MessageType.Request, FunctionType.SerialApiStarted, new byte[] { 0x02, 0x00, 0x01, 0x02, 0x07, 0x00 }).Serialize().ValueOrThrow());
    }

    // ── Bootloader ──

    private void StartBootloader()
    {
        InBootloader = true;
        _rx = Channel.CreateUnbounded<byte>();
        _ = Task.Run(async () =>
        {
            await ReenumerateAsync();
            await RunAsync();
        });
    }

    private void PrintMenu() => Print($"\r\nGecko Bootloader v3.00.01\r\n{Menu}BL > \0");

    private void PrintAborted(byte code, string prefix = "block")
    {
        // The real bootloader sends the NUL of the error message before the code.
        Print("\r\nSerial upload aborted\r\n\0");
        Print($"\r\n{prefix} error 0x\0{code:X2}\r\n");
    }

    private async Task RunAsync(bool printMenu = true)
    {
        lock (_gate)
        {
            if (_running) return;
            _running = true;
        }
        await Task.Delay(10);
        if (printMenu) PrintMenu();
        while (!_destroyed.IsCancellationRequested && InBootloader)
        {
            if (await ReadAsync(1, TimeSpan.FromMilliseconds(500)) is not [var c]) continue;
            switch (c)
            {
                case (byte)'1':
                    await UploadAsync();
                    PrintMenu();
                    break;
                case (byte)'2' when AppValid:
                    await StartApplicationAsync();
                    return;
                default:
                    await Task.Delay(10);
                    PrintMenu();
                    break;
            }
        }
        _running = false;
    }

    private async Task<byte[]> ReadAsync(int count, TimeSpan timeout)
    {
        List<byte> bytes = [];
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_destroyed.Token);
        cts.CancelAfter(timeout);
        try
        {
            while (bytes.Count < count) bytes.Add(await _rx.Reader.ReadAsync(cts.Token));
        }
        catch (OperationCanceledException) { }
        return [.. bytes];
    }

    private void FlushRx()
    {
        while (_rx.Reader.TryRead(out _)) { }
    }

    private async Task<bool> WaitForRxAsync(TimeSpan timeout)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_destroyed.Token);
        cts.CancelAfter(timeout);
        try { return await _rx.Reader.WaitToReadAsync(cts.Token); }
        catch (OperationCanceledException) { return false; }
    }

    private async Task UploadAsync()
    {
        Uploads++;
        AcceptedBlocks = 0;
        lock (_gate) _image.Clear();
        _attempts.Clear();
        byte last = 0;
        var started = false;
        var dropNextNak = false;

        Print("\r\nbegin upload\r\n\0");
        await Task.Delay(5);
        FlushRx();
        for (var retries = 60; !_destroyed.IsCancellationRequested; )
        {
            Send((byte)'C');
            if (await WaitForRxAsync(CInterval)) break;
            if (--retries != 0) continue;
            Send(0x18, 0x18, 0x18);
            return;
        }

        while (!_destroyed.IsCancellationRequested)
        {
            var fault = (Fault: XModemFault.None, Code: (byte)0);
            var packet = await ReadAsync(1, PacketTimeout);
            if (packet is [0x01])
            {
                var header = await ReadAsync(2, PacketTimeout);
                if (header.Length == 2)
                {
                    var attempt = _attempts[header[0]] = _attempts.GetValueOrDefault(header[0]) + 1;
                    fault = Fault?.Invoke((header[0], attempt, Uploads)) ?? fault;
                    if (fault.Fault == XModemFault.DropHostByte) await ReadAsync(1, PacketTimeout);
                }
                packet = [0x01, .. header, .. await ReadAsync(PacketSize - 3, PacketTimeout)];
                if (packet.Length != PacketSize) packet = [];
            }
            if (packet.Length == 0)
            {
                if (dropNextNak) dropNextNak = false;
                else Send(0x15);
                continue;
            }

            if (packet[0] == 0x04)
            {
                var complete = AcceptedBlocks > 0;
                Send(complete ? [0x06] : [0x18, 0x18, 0x18]);
                FlushRx();
                await Task.Delay(10);
                if (complete)
                {
                    Print("\r\nSerial upload complete\r\n\0");
                    AppValid = !NewImageIsBroken;
                    CompletedUploads++;
                }
                else
                {
                    PrintAborted(0x18);
                }
                return;
            }
            if (packet[0] != 0x01)
            {
                if (IgnoreCancel) continue;
                Send(0x18, 0x18, 0x18);
                FlushRx();
                await Task.Delay(10);
                PrintAborted(packet[0] is 0x18 or 0x43 or 0x03 ? (byte)0x18 : (byte)0x21);
                return;
            }

            var repeated = started && packet[1] == last;
            if (!repeated)
            {
                if (packet[1] != (byte)(last + 1) || packet[1] + packet[2] != 0xFF
                    || Crc16.Compute(packet.AsSpan(3, 128), 0) != ((packet[131] << 8) | packet[132]))
                {
                    Send(0x15);
                    continue;
                }
                if (fault.Fault is XModemFault.AbortBlock or XModemFault.AbortFile)
                {
                    Send(0x18, 0x18, 0x18);
                    FlushRx();
                    await Task.Delay(10);
                    PrintAborted(fault.Code, fault.Fault == XModemFault.AbortFile ? "file" : "block");
                    return;
                }
                started = true;
                last = packet[1];
                AcceptedBlocks++;
                AppValid = false;
                lock (_gate) _image.AddRange(packet.AsSpan(3, 128));
            }
            switch (fault.Fault)
            {
                case XModemFault.Unplug:
                    Unplug();
                    return;
                case XModemFault.DropAck:
                    break;
                case XModemFault.DropAckAndNak:
                    dropNextNak = true;
                    break;
                case XModemFault.DelayAck:
                    await Task.Delay(1500 / Scale);
                    Send(0x06);
                    break;
                default:
                    Send(0x06);
                    break;
            }
        }
    }
}
