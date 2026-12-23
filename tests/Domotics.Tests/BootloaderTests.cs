using CL.Domotics.Protocols.ZWave;
using CL.Domotics.Protocols.ZWave.Core;
using CL.Domotics.Protocols.ZWave.Driver;
using CL.Domotics.Protocols.ZWave.Library;
using CL.Domotics.Protocols.ZWave.Serial;
using CL.Domotics.Protocols.ZWave.Serial.Api.Capability;
using CL.Domotics.Protocols.ZWave.Serial.Host;
using CL.Domotics.Protocols.ZWave.Serial.Modes;
using CodeLogic.Core.Events;
using Domotics.Tests.Mocks;

namespace Domotics.Tests;

/// <summary>Bootloader detection, recovery and controller firmware updates against <see cref="MockGeckoBootloader"/>.</summary>
public sealed class BootloaderTests : IAsyncDisposable
{
    private static TimeSpan Ms(int ms) => TimeSpan.FromMilliseconds(ms);

    private static readonly ZWaveTimeouts Fast = new()
    {
        Ack = Ms(300),
        Response = Ms(500),
        SerialApiStarted = Ms(300),
        Bootloader = new BootloaderTimeouts
        {
            DetectNak = Ms(100), Detect = Ms(200), PartialOutput = Ms(100), Enter = Ms(1000), BeginUpload = Ms(1000), ReadyForData = Ms(500),
            Block = Ms(700), AbortReason = Ms(500), Complete = Ms(500), Cancel = Ms(500), RunApplication = Ms(300), RetryUpload = Ms(10),
            ReopenPort = Ms(20), PollDelays = [Ms(20), Ms(50)], CliAnswer = Ms(500), CliReady = Ms(10), CliRetry = Ms(20),
        },
    };

    // Starts with the GBL magic; 5 blocks with the last one incomplete.
    private static readonly byte[] Firmware = [0xEB, 0x17, 0xA6, 0x03, .. Enumerable.Range(4, 600).Select(i => (byte)(i * 7))];

    private MockGeckoBootloader? _stick;
    private SerialApiHost? _host;
    private ZWaveDriver? _driver;
    private readonly RecordedList<ControllerFirmwareUpdateResult> _finished = [];
    private readonly RecordedList<ControllerFirmwareUpdateProgress> _progress = [];
    private readonly RecordedList<SerialMode> _modes = [];

    public async ValueTask DisposeAsync()
    {
        _stick?.Destroy();
        if (_driver is not null) await _driver.DisposeAsync();
        if (_host is not null) await _host.DisposeAsync();
    }

    private async Task<ZWaveDriver> CreateAsync(MockGeckoBootloader stick, BootloaderMode mode = BootloaderMode.Recover, int attempts = 3)
    {
        _stick = stick;
        _host = new SerialApiHost(stick, Fast);
        (await _host.StartAsync()).ThrowIfFailure();
        _driver = new ZWaveDriver(_host, new ZWaveDriverOptions { BootloaderMode = mode, ControllerFirmwareUpdateAttempts = attempts });
        _driver.ControllerFirmwareUpdateFinished += _finished.Add;
        _driver.ControllerFirmwareUpdateProgressed += _progress.Add;
        _driver.ModeChanged += _modes.Add;
        return _driver;
    }

    private async Task<ZWaveDriver> StartAsync(MockGeckoBootloader stick, BootloaderMode mode = BootloaderMode.Recover, int attempts = 3)
    {
        var driver = await CreateAsync(stick, mode, attempts);
        (await driver.StartAsync()).ThrowIfFailure();
        return driver;
    }

    private static Func<(int Block, int Attempt, int Upload), (XModemFault, byte)> On(int block, XModemFault fault, int? attempt = null, int? upload = null, byte code = 0) =>
        x => x.Block == block && (attempt ?? x.Attempt) == x.Attempt && (upload ?? x.Upload) == x.Upload ? (fault, code) : (XModemFault.None, (byte)0);

    private static byte[] Padded(byte[] image) => [.. image, .. Enumerable.Repeat((byte)0xFF, (128 - image.Length % 128) % 128)];

    private void AssertFlashed(MockGeckoBootloader stick)
    {
        Assert.Equal(Padded(Firmware), stick.Image);
        Assert.Equal(1, stick.CompletedUploads);
        Assert.False(stick.InBootloader);
        Assert.Equal(SerialMode.SerialApi, _driver!.Mode);
        Assert.NotNull(_driver.Identity);
        Assert.False(_driver.IsControllerFirmwareUpdateInProgress);
    }

    // ── Start-up ────────────────────────────────────────────────────────────

    [Fact]
    public async Task Serial_API_controller_starts_as_before()
    {
        var stick = new MockGeckoBootloader();
        var driver = await StartAsync(stick);

        Assert.Equal(SerialMode.SerialApi, driver.Mode);
        Assert.Equal(0xC0FFEE01, driver.Identity!.HomeId);
        Assert.Equal(new ushort[] { 1, 2, 5 }, driver.Nodes.Keys.Order());
        Assert.Equal([(byte)0x15], stick.Written[0]); // the NAK that resets the communication
        Assert.Equal(FunctionType.GetSerialApiCapabilities, stick.Requests[0].Function);
        Assert.Null(_host!.Bootloader);
    }

    [Fact]
    public async Task Printable_garbage_at_start_does_not_stop_a_serial_API_controller()
    {
        var stick = new MockGeckoBootloader();
        var driver = await CreateAsync(stick);
        var start = driver.StartAsync();
        await Task.Delay(20);
        stick.Send("AB"u8.ToArray());

        (await start).ThrowIfFailure();
        Assert.Equal(SerialMode.SerialApi, driver.Mode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(1)]
    [InlineData(7)]
    public async Task Controller_in_the_bootloader_is_recovered(int? chunkSize)
    {
        var stick = new MockGeckoBootloader { InBootloader = true, ChunkSize = chunkSize };
        var driver = await StartAsync(stick);

        Assert.Equal(SerialMode.SerialApi, driver.Mode);
        Assert.False(stick.InBootloader);
        Assert.NotNull(driver.Identity);
    }

    [Fact]
    public async Task Controller_left_in_the_middle_of_an_upload_is_detected()
    {
        var stick = new MockGeckoBootloader();
        stick.StartInUpload();
        var driver = await CreateAsync(stick, BootloaderMode.Stay);
        // Only what comes after the detection started counts: the C bytes sent before are read as Serial API garbage.
        (await driver.StartAsync()).ThrowIfFailure();
        Assert.Equal(SerialMode.Bootloader, driver.Mode);
    }

    [Fact]
    public async Task Stuck_controller_fails_to_start_by_default()
    {
        var driver = await CreateAsync(new MockGeckoBootloader { InBootloader = true, AppValid = false });
        var r = await driver.StartAsync();

        Assert.Equal(ZWaveErrors.StuckInBootloader, r.Error!.Code);
        Assert.Equal(SerialMode.Bootloader, driver.Mode);
    }

    [Fact]
    public async Task Stuck_controller_can_be_flashed_when_allowed()
    {
        var stick = new MockGeckoBootloader { InBootloader = true, AppValid = false };
        var driver = await StartAsync(stick, BootloaderMode.Allow);
        Assert.Equal(SerialMode.Bootloader, driver.Mode);
        Assert.Null(driver.Identity);
        Assert.Equal("3.00.01", _host!.Bootloader!.Version);
        Assert.Equal(3, _host.Bootloader.FindOption("EBL info")!.Number);
        Assert.Equal(ZWaveErrors.WrongMode, (await _host.SendAsync(new GetControllerVersionRequest())).Error!.Code);
        Assert.Equal(ZWaveErrors.NotSupported, (await _host.Bootloader.SelectOptionAsync("nope")).Error!.Code);

        var r = (await driver.UpdateControllerFirmwareAsync(Firmware)).ValueOrThrow();

        Assert.True(r.Success);
        AssertFlashed(stick);
        Assert.Equal(new ushort[] { 1, 2, 5 }, driver.Nodes.Keys.Order());
    }

    [Fact]
    public async Task Stay_keeps_the_controller_in_the_bootloader_also_after_an_update()
    {
        var stick = new MockGeckoBootloader { InBootloader = true };
        var driver = await StartAsync(stick, BootloaderMode.Stay);
        Assert.Equal(SerialMode.Bootloader, driver.Mode);

        var r = (await driver.UpdateControllerFirmwareAsync(Firmware)).ValueOrThrow();
        Assert.True(r.Success);
        Assert.Equal(SerialMode.Bootloader, r.Mode);

        Assert.Equal(SerialMode.SerialApi, (await driver.LeaveBootloaderAsync()).ValueOrThrow());
        AssertFlashed(stick);
    }

    // ── Entering and leaving ────────────────────────────────────────────────

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Entering_and_leaving(bool noStartedMessage, bool reenumerates)
    {
        var stick = new MockGeckoBootloader { NoStartedMessage = noStartedMessage, ReenumeratesOnReset = reenumerates };
        var driver = await StartAsync(stick);
        var node = driver.Nodes[2]; // keeps what is known about it

        (await driver.EnterBootloaderAsync()).ThrowIfFailure();
        Assert.Equal(SerialMode.Bootloader, driver.Mode);
        (await driver.EnterBootloaderAsync()).ThrowIfFailure(); // already there
        Assert.Equal(ZWaveErrors.WrongMode, (await _host!.SendAsync(new GetControllerVersionRequest())).Error!.Code);

        Assert.Equal(SerialMode.SerialApi, (await driver.LeaveBootloaderAsync()).ValueOrThrow());
        Assert.Equal(SerialMode.SerialApi, driver.Mode);
        Assert.True((await _host!.SendAsync(new GetControllerVersionRequest())).IsSuccess);
        Assert.Same(node, driver.Nodes[2]);
        Assert.Equal([SerialMode.Bootloader, SerialMode.SerialApi], _modes);
        Assert.Equal(ZWaveErrors.WrongMode, (await driver.LeaveBootloaderAsync()).Error!.Code);
    }

    [Fact]
    public async Task Sixteen_bit_node_ids_are_switched_on_again()
    {
        var stick = new MockGeckoBootloader();
        var driver = await StartAsync(stick);
        (await _host!.SendAsync(new SerialApiSetupSetNodeIdTypeRequest(NodeIdType.Long))).ValueOrThrow();
        _host!.Context.NodeIdType = driver.Context.NodeIdType = NodeIdType.Long;

        (await driver.EnterBootloaderAsync()).ThrowIfFailure();
        Assert.False(stick.Writing16BitNodeIds);
        (await driver.LeaveBootloaderAsync()).ValueOrThrow();

        Assert.True(stick.Writing16BitNodeIds);
        Assert.Equal(NodeIdType.Long, driver.Context.NodeIdType);
        Assert.Equal(1, driver.Identity!.OwnNodeId);
    }

    [Fact]
    public async Task Controller_that_ignores_the_command_goes_on_working()
    {
        var driver = await StartAsync(new MockGeckoBootloader { IgnoresEnterBootloader = true });

        Assert.Equal(ZWaveErrors.BootloaderTimeout, (await driver.EnterBootloaderAsync()).Error!.Code);
        Assert.Equal(SerialMode.SerialApi, driver.Mode);

        var r = (await driver.UpdateControllerFirmwareAsync(Firmware)).ValueOrThrow();
        Assert.Equal(ControllerFirmwareUpdateStatus.BootloaderNotEntered, r.Status);
        Assert.Equal(SerialMode.SerialApi, r.Mode);
        Assert.Single(_finished);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(1)]
    public async Task End_device_command_line_is_detected_and_can_enter_the_bootloader(int? chunkSize)
    {
        var stick = new MockGeckoBootloader { Cli = true, ChunkSize = chunkSize };
        var driver = await StartAsync(stick);
        Assert.Equal(SerialMode.Cli, driver.Mode);
        Assert.Null(driver.Identity);
        var cli = _host!.Cli!;
        Assert.Equal(["set_region", "bootloader"], cli.Commands.Keys);
        Assert.Equal("ok", (await cli.ExecuteCommandAsync("set_region EU")).ValueOrThrow());
        Assert.Equal(ZWaveErrors.NotSupported, (await cli.ExecuteCommandAsync("nope")).Error!.Code);

        (await driver.EnterBootloaderAsync()).ThrowIfFailure();
        Assert.Equal(SerialMode.Bootloader, driver.Mode);
        Assert.Equal(SerialMode.Cli, (await driver.LeaveBootloaderAsync()).ValueOrThrow());

        var r = (await driver.UpdateControllerFirmwareAsync(Firmware)).ValueOrThrow();
        Assert.True(r.Success);
        Assert.Equal(SerialMode.Cli, r.Mode);
        Assert.Equal(Padded(Firmware), stick.Image);
    }

    // ── Updates ─────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(null, false)]
    [InlineData(1, false)]
    [InlineData(null, true)]
    public async Task Update_transfers_the_image_byte_for_byte(int? chunkSize, bool reenumerates)
    {
        var stick = new MockGeckoBootloader { ChunkSize = chunkSize, ReenumeratesOnReset = reenumerates };
        var driver = await StartAsync(stick);
        var reported = new RecordedList<ControllerFirmwareUpdateProgress>();

        var r = (await driver.UpdateControllerFirmwareAsync("stick.gbl", Firmware, new Recorder(reported))).ValueOrThrow();

        Assert.True(r.Success);
        Assert.Equal(SerialMode.SerialApi, r.Mode);
        AssertFlashed(stick);
        Assert.Equal([20, 40, 60, 80, 100], _progress.Select(p => p.Progress));
        Assert.Equal(_progress, reported);
        Assert.Equal(r, Assert.Single(_finished));
        Assert.Equal([SerialMode.Bootloader, SerialMode.SerialApi], _modes);
    }

    [Fact]
    public async Task Update_with_more_than_255_blocks_wraps_the_block_number()
    {
        var stick = new MockGeckoBootloader();
        var driver = await StartAsync(stick);
        var image = new byte[300 * 128];
        new Random(3).NextBytes(image);
        Firmware.AsSpan(0, 4).CopyTo(image);

        Assert.True((await driver.UpdateControllerFirmwareAsync(image)).ValueOrThrow().Success);
        Assert.Equal(image, stick.Image);
    }

    private sealed class Recorder(RecordedList<ControllerFirmwareUpdateProgress> list) : IProgress<ControllerFirmwareUpdateProgress>
    {
        public void Report(ControllerFirmwareUpdateProgress value) => list.Add(value);
    }

    [Theory]
    [InlineData(nameof(XModemFault.DropAck))]
    [InlineData(nameof(XModemFault.DropAckAndNak))]
    [InlineData(nameof(XModemFault.DropHostByte))]
    [InlineData(nameof(XModemFault.DelayAck))]
    public async Task Update_sends_a_block_again(string fault)
    {
        var stick = new MockGeckoBootloader { Fault = On(3, Enum.Parse<XModemFault>(fault), attempt: 1) };
        var driver = await StartAsync(stick);

        Assert.True((await driver.UpdateControllerFirmwareAsync(Firmware)).ValueOrThrow().Success);
        Assert.Equal(1, stick.Uploads);
        AssertFlashed(stick);
    }

    [Fact]
    public async Task Update_is_started_again_when_a_block_keeps_failing()
    {
        var stick = new MockGeckoBootloader { Fault = On(3, XModemFault.DropAck, upload: 1) };
        var driver = await StartAsync(stick);

        Assert.True((await driver.UpdateControllerFirmwareAsync(Firmware)).ValueOrThrow().Success);
        Assert.Equal(2, stick.Uploads);
        AssertFlashed(stick);
        Assert.Single(_finished);
    }

    [Fact]
    public async Task Failed_update_leaves_the_controller_in_the_bootloader_and_the_next_one_succeeds()
    {
        var stick = new MockGeckoBootloader { Fault = On(3, XModemFault.DropAck, upload: 1) };
        var driver = await StartAsync(stick, attempts: 1);

        var first = (await driver.UpdateControllerFirmwareAsync(Firmware)).ValueOrThrow();
        Assert.Equal(ControllerFirmwareUpdateStatus.RetryLimitReached, first.Status);
        Assert.Equal(SerialMode.Bootloader, first.Mode);
        Assert.Equal(SerialMode.Bootloader, driver.Mode);
        Assert.False(stick.AppValid);

        Assert.True((await driver.UpdateControllerFirmwareAsync(Firmware)).ValueOrThrow().Success);
        AssertFlashed(stick);
    }

    [Fact]
    public async Task Upload_that_cannot_be_cancelled_stays_in_the_bootloader()
    {
        var stick = new MockGeckoBootloader { IgnoreCancel = true, Fault = On(3, XModemFault.DropAck) };
        var driver = await StartAsync(stick, attempts: 1);

        var r = (await driver.UpdateControllerFirmwareAsync(Firmware)).ValueOrThrow();

        Assert.False(r.Success);
        Assert.Equal(SerialMode.Bootloader, r.Mode);
        Assert.True(stick.InBootloader);
        Assert.Equal(ControllerFirmwareUpdateStatus.Timeout, (await driver.UpdateControllerFirmwareAsync(Firmware)).ValueOrThrow().Status);
        Assert.Equal(1, stick.Uploads);
    }

    [Theory]
    [InlineData(nameof(XModemFault.AbortFile), 0x44, "data it cannot parse", 1, null)]
    [InlineData(nameof(XModemFault.AbortFile), 0x44, "data it cannot parse", 1, 1)]
    [InlineData(nameof(XModemFault.AbortFile), 0x18, "rejected the image", 1, null)]
    [InlineData(nameof(XModemFault.AbortBlock), 0x18, "transfer was canceled", 1, null)]
    [InlineData(nameof(XModemFault.AbortBlock), 0x25, "out of order", 3, null)] // a transfer error: tried again
    public async Task Update_aborted_by_the_bootloader_says_why(string fault, byte code, string message, int uploads, int? chunkSize)
    {
        var stick = new MockGeckoBootloader { ChunkSize = chunkSize, Fault = On(1, Enum.Parse<XModemFault>(fault), code: code) };
        var driver = await StartAsync(stick);

        var r = (await driver.UpdateControllerFirmwareAsync(Firmware)).ValueOrThrow();

        Assert.Equal(ControllerFirmwareUpdateStatus.Aborted, r.Status);
        Assert.Equal(code, r.BootloaderErrorCode);
        Assert.Contains(message, r.Message, StringComparison.Ordinal);
        Assert.Equal(uploads, stick.Uploads);
        // Rejected before the first block was written: the old firmware still runs.
        Assert.Equal(SerialMode.SerialApi, r.Mode);
        Assert.True((await _host!.SendAsync(new GetControllerVersionRequest())).IsSuccess);
    }

    [Fact]
    public async Task Update_can_be_cancelled()
    {
        var stick = new MockGeckoBootloader();
        var driver = await StartAsync(stick);
        using var cts = new CancellationTokenSource();
        driver.ControllerFirmwareUpdateProgressed += p => { if (p.SentFragments == 2) cts.Cancel(); };

        var r = await driver.UpdateControllerFirmwareAsync(Firmware, cancellationToken: cts.Token);

        Assert.Equal(ZWaveErrors.Cancelled, r.Error!.Code);
        var finished = Assert.Single(_finished);
        Assert.Equal(ControllerFirmwareUpdateStatus.Cancelled, finished.Status);
        Assert.Equal(SerialMode.Bootloader, finished.Mode);
        Assert.Equal(SerialMode.Bootloader, driver.Mode);
        Assert.Equal(1, stick.Uploads);

        Assert.True((await driver.UpdateControllerFirmwareAsync(Firmware)).ValueOrThrow().Success);
        AssertFlashed(stick);
    }

    [Fact]
    public async Task Cancelled_before_the_start_touches_nothing()
    {
        var stick = new MockGeckoBootloader();
        var driver = await StartAsync(stick);
        var r = await driver.UpdateControllerFirmwareAsync(Firmware, cancellationToken: new CancellationToken(true));
        Assert.Equal(ZWaveErrors.Cancelled, r.Error!.Code);
        Assert.False(stick.InBootloader);
        Assert.Empty(_finished);
    }

    [Fact]
    public async Task Wrong_files_are_refused_before_the_bootloader_is_entered()
    {
        var stick = new MockGeckoBootloader();
        var driver = await StartAsync(stick);

        Assert.Equal(ZWaveErrors.FirmwareFileInvalid, (await driver.UpdateControllerFirmwareAsync("stick.gbl", new byte[500])).Error!.Code);
        Assert.Equal(ZWaveErrors.FirmwareFileInvalid, (await driver.UpdateControllerFirmwareAsync("stick.bin", new byte[500])).Error!.Code);
        Assert.Equal(ZWaveErrors.FirmwareFileInvalid, (await driver.UpdateControllerFirmwareAsync(ReadOnlyMemory<byte>.Empty)).Error!.Code);

        Assert.DoesNotContain(stick.Requests, m => m.Function == FunctionType.EnterBootloader);
        Assert.False(driver.IsControllerFirmwareUpdateInProgress);
        Assert.Empty(_finished);
    }

    [Fact]
    public async Task Bootloader_without_upload_is_left_again()
    {
        var driver = await StartAsync(new MockGeckoBootloader { Menu = "2. run\r\n" });
        Assert.Equal(ZWaveErrors.NotSupported, (await driver.UpdateControllerFirmwareAsync(Firmware)).Error!.Code);
        Assert.Equal(SerialMode.SerialApi, driver.Mode);
    }

    [Fact]
    public async Task Accepted_image_that_does_not_start_is_not_a_success()
    {
        var driver = await StartAsync(new MockGeckoBootloader { NewImageIsBroken = true });
        var r = (await driver.UpdateControllerFirmwareAsync(Firmware)).ValueOrThrow();
        Assert.Equal(ControllerFirmwareUpdateStatus.ApplicationNotStarted, r.Status);
        Assert.Equal(SerialMode.Bootloader, r.Mode);
    }

    [Fact]
    public async Task Broken_connection_ends_the_update_at_once()
    {
        var driver = await StartAsync(new MockGeckoBootloader { Fault = On(2, XModemFault.Unplug) });
        var r = (await driver.UpdateControllerFirmwareAsync(Firmware)).ValueOrThrow();
        Assert.Equal(ControllerFirmwareUpdateStatus.ConnectionLost, r.Status);
        Assert.Equal(SerialMode.Unknown, r.Mode);
    }

    [Fact]
    public async Task Only_one_update_runs_and_a_throwing_handler_does_not_stop_it()
    {
        var stick = new MockGeckoBootloader { Fault = On(1, XModemFault.DelayAck) };
        var driver = await StartAsync(stick);
        driver.ControllerFirmwareUpdateProgressed += _ => throw new InvalidOperationException("handler");

        var first = driver.UpdateControllerFirmwareAsync(Firmware);
        Assert.True(driver.IsControllerFirmwareUpdateInProgress);
        Assert.Equal(ZWaveErrors.FirmwareUpdateBusy, (await driver.UpdateControllerFirmwareAsync(Firmware)).Error!.Code);
        Assert.Equal(ZWaveErrors.FirmwareUpdateBusy, (await driver.UpdateFirmwareAsync(2, new FirmwareImage(Firmware))).Error!.Code);
        Assert.Equal(ZWaveErrors.FirmwareUpdateBusy, (await driver.LeaveBootloaderAsync()).Error!.Code);

        Assert.True((await first).ValueOrThrow().Success);
        AssertFlashed(stick);
    }

    [Fact]
    public async Task Update_of_a_500_series_controller_goes_through_its_NVM()
    {
        var fake = new FakeController();
        var nvm = new FakeNvm(new byte[16 * 1024]);
        nvm.Attach(fake);
        _host = new SerialApiHost(fake, Fast);
        (await _host.StartAsync()).ThrowIfFailure();
        _host.Context.SdkVersion = new Version(6, 81, 6);
        _host.Context.SupportedFunctions = new HashSet<FunctionType> { FunctionType.SetRFReceiveMode, FunctionType.SoftReset, FunctionType.GetControllerId, FunctionType.GetControllerVersion, FunctionType.FirmwareUpdateNvm };
        _driver = new ZWaveDriver(_host);
        _driver.ControllerFirmwareUpdateFinished += _finished.Add;
        _driver.ControllerFirmwareUpdateProgressed += _progress.Add;
        var image = new byte[200];
        new Random(1).NextBytes(image);

        Assert.Equal(ZWaveErrors.FirmwareFileInvalid, (await _driver.UpdateControllerFirmwareAsync(Firmware)).Error!.Code);
        Assert.Equal(ZWaveErrors.NotSupported, (await _driver.EnterBootloaderAsync()).Error!.Code);
        Assert.Empty(nvm.Log);
        nvm.OtwCrcValid = false;
        Assert.Equal(ControllerFirmwareUpdateStatus.Aborted, (await _driver.UpdateControllerFirmwareAsync(image)).ValueOrThrow().Status);
        nvm.OtwCrcValid = true;
        var r = (await _driver.UpdateControllerFirmwareAsync(image)).ValueOrThrow();

        Assert.True(r.Success);
        Assert.Equal(SerialMode.SerialApi, r.Mode);
        Assert.Equal(image, nvm.OtwRegion.AsSpan(0, 200).ToArray());
        Assert.True(nvm.NewImage);
        Assert.Equal(100, _progress[^1].Progress);
        Assert.Equal(2, _finished.Count);
    }

    // ── Library ─────────────────────────────────────────────────────────────

    private sealed class LibraryRig : IAsyncDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), $"zwave-boot-{Guid.NewGuid():N}");
        public MockGeckoBootloader Stick { get; }
        public ZWaveController Controller { get; }
        public RecordedList<IEvent> Events { get; } = [];

        public LibraryRig(MockGeckoBootloader stick, BootloaderMode mode)
        {
            Stick = stick;
            var bus = new EventBus();
            bus.Subscribe<ZWaveControllerReadyEvent>(Events.Add);
            bus.Subscribe<ZWaveControllerModeEvent>(Events.Add);
            bus.Subscribe<ZWaveControllerFirmwareProgressEvent>(Events.Add);
            bus.Subscribe<ZWaveControllerFirmwareFinishedEvent>(Events.Add);
            var config = new ZWaveControllerConfig
            {
                Name = "Test", Port = "mock", BootloaderMode = mode, InterviewOnStart = false, RefreshOnConnect = false, HealthMinutes = 0,
                RefreshStaleValues = false, AdvertiseNodeInformation = false, ReconnectSeconds = 1,
            };
            Controller = new ZWaveController(config, ZWaveKeyStore.LoadOrCreate(Path.Combine(_root, "keys.json")).ValueOrThrow(), _root, events: bus)
            {
                TransportFactory = () => stick,
                HostTimeouts = Fast,
            };
        }

        public async ValueTask DisposeAsync()
        {
            await Controller.DisposeAsync();
            Stick.Destroy();
            try { Directory.Delete(_root, true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public async Task Library_updates_the_stick_and_connects_again()
    {
        await using var rig = new LibraryRig(new MockGeckoBootloader(), BootloaderMode.Recover);
        (await rig.Controller.StartAsync()).ThrowIfFailure();
        var before = rig.Controller.Driver;

        var r = (await rig.Controller.UpdateControllerFirmwareAsync("stick.gbl", Firmware)).ValueOrThrow();

        Assert.True(r.Success);
        Assert.Equal(Padded(Firmware), rig.Stick.Image);
        Assert.True(rig.Controller.IsConnected);
        Assert.NotSame(before, rig.Controller.Driver);
        Assert.Equal(2, rig.Events.OfType<ZWaveControllerReadyEvent>().Count());
        Assert.Equal(5, rig.Events.OfType<ZWaveControllerFirmwareProgressEvent>().Count());
        Assert.True(Assert.Single(rig.Events.OfType<ZWaveControllerFirmwareFinishedEvent>()).Result.Success);
        Assert.Equal([(SerialMode.Bootloader, "3.00.01"), (SerialMode.SerialApi, null)],
            rig.Events.OfType<ZWaveControllerModeEvent>().Select(e => (e.Mode, e.BootloaderVersion)));
    }

    [Fact]
    public async Task Library_connects_to_a_stuck_stick_when_allowed()
    {
        await using var rig = new LibraryRig(new MockGeckoBootloader { InBootloader = true, AppValid = false }, BootloaderMode.Allow);
        (await rig.Controller.StartAsync()).ThrowIfFailure();
        Assert.False(rig.Controller.IsConnected);
        Assert.Equal(SerialMode.Bootloader, rig.Controller.Mode);
        Assert.True(rig.Controller.Health().IsUnhealthy);
        Assert.Empty(rig.Events.OfType<ZWaveControllerReadyEvent>());
        Assert.Equal(ZWaveErrors.NotConnected, (await rig.Controller.SaveCacheAsync()).Error!.Code);

        Assert.True((await rig.Controller.UpdateControllerFirmwareAsync(Firmware)).ValueOrThrow().Success);
        Assert.True(rig.Controller.IsConnected);
        Assert.Single(rig.Events.OfType<ZWaveControllerReadyEvent>());
    }

    [Fact]
    public async Task Library_reports_a_stuck_stick_by_default()
    {
        await using var rig = new LibraryRig(new MockGeckoBootloader { InBootloader = true, AppValid = false }, BootloaderMode.Recover);
        Assert.Equal(ZWaveErrors.StuckInBootloader, (await rig.Controller.StartAsync()).Error!.Code);
        Assert.Equal(ZWaveErrors.StuckInBootloader, (await rig.Controller.UpdateControllerFirmwareAsync(Firmware)).Error!.Code);
        Assert.Equal(SerialMode.Bootloader, Assert.Single(rig.Events.OfType<ZWaveControllerModeEvent>()).Mode);
    }

    [Fact]
    public async Task Library_keeps_a_stick_reachable_after_a_failed_update_and_a_lost_connection()
    {
        await using var rig = new LibraryRig(new MockGeckoBootloader { Fault = On(2, XModemFault.Unplug, upload: 1) }, BootloaderMode.Recover);
        (await rig.Controller.StartAsync()).ThrowIfFailure();

        var r = (await rig.Controller.UpdateControllerFirmwareAsync(Firmware)).ValueOrThrow();
        Assert.Equal(ControllerFirmwareUpdateStatus.ConnectionLost, r.Status);
        for (var i = 0; i < 100 && rig.Controller.Mode != SerialMode.Bootloader; i++) await Task.Delay(50);
        Assert.Equal(SerialMode.Bootloader, rig.Controller.Mode);

        Assert.True((await rig.Controller.UpdateControllerFirmwareAsync(Firmware)).ValueOrThrow().Success);
        Assert.True(rig.Controller.IsConnected);
    }

    [Fact]
    public async Task Library_enters_and_leaves_the_bootloader()
    {
        await using var rig = new LibraryRig(new MockGeckoBootloader(), BootloaderMode.Recover);
        (await rig.Controller.StartAsync()).ThrowIfFailure();
        (await rig.Controller.EnterBootloaderAsync()).ThrowIfFailure();
        Assert.False(rig.Controller.IsConnected);
        Assert.Equal(SerialMode.SerialApi, (await rig.Controller.LeaveBootloaderAsync()).ValueOrThrow());
        Assert.True(rig.Controller.IsConnected);
    }
}
