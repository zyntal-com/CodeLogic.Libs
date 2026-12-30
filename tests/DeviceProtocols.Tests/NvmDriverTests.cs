using CL.DeviceProtocols.Protocols.ZWave;
using CL.DeviceProtocols.Protocols.ZWave.Driver;
using CL.DeviceProtocols.Protocols.ZWave.Serial;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Nvm;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;
using DeviceProtocols.Tests.Mocks;

namespace DeviceProtocols.Tests;

/// <summary>Raw NVM backup/restore and the 500-series OTW update against an in-memory NVM (<see cref="FakeNvm"/>).</summary>
public class NvmDriverTests
{
    private static readonly ZWaveTimeouts Fast = new()
    {
        Ack = TimeSpan.FromMilliseconds(300),
        Response = TimeSpan.FromMilliseconds(500),
        SerialApiStarted = TimeSpan.FromMilliseconds(500),
    };

    private static readonly FunctionType[] Common =
        [FunctionType.SetRFReceiveMode, FunctionType.SoftReset, FunctionType.GetControllerId, FunctionType.GetControllerVersion];

    private static readonly FunctionType[] Functions500 =
    [
        .. Common, FunctionType.GetNvmId, FunctionType.ExtNvmReadLongBuffer, FunctionType.ExtNvmWriteLongBuffer,
        FunctionType.ExtNvmReadLongByte, FunctionType.ExtNvmWriteLongByte, FunctionType.FirmwareUpdateNvm,
    ];

    private static readonly FunctionType[] Functions700 = [.. Common, FunctionType.NvmOperations];

    private static readonly FunctionType[] FunctionsExt = [.. Common, FunctionType.NvmOperations, FunctionType.ExtendedNvmOperations];

    private sealed class Rig : IAsyncDisposable
    {
        public required FakeController Fake { get; init; }
        public required FakeNvm Nvm { get; init; }
        public required SerialApiHost Host { get; init; }
        public required ZWaveDriver Driver { get; init; }
        public required TestLogger Log { get; init; }

        public async ValueTask DisposeAsync()
        {
            await Driver.DisposeAsync();
            await Host.DisposeAsync();
            await Fake.DisposeAsync();
        }
    }

    private sealed class SyncProgress<T> : IProgress<T>
    {
        public RecordedList<T> Reports { get; } = [];
        public void Report(T value) => Reports.Add(value);
    }

    private static async Task<Rig> StartAsync(byte[] nvmData, FunctionType[] functions, Version sdk)
    {
        var fake = new FakeController();
        var nvm = new FakeNvm(nvmData);
        nvm.Attach(fake);
        var host = new SerialApiHost(fake, Fast);
        (await host.StartAsync()).ThrowIfFailure();
        host.Context.SdkVersion = sdk;
        host.Context.SupportedFunctions = functions.ToHashSet();
        var log = new TestLogger();
        var driver = new ZWaveDriver(host, logger: log);
        return new Rig { Fake = fake, Nvm = nvm, Host = host, Driver = driver, Log = log };
    }

    private static byte[] Pattern(int size, int seed)
    {
        var data = new byte[size];
        var rng = new Random(seed);
        rng.NextBytes(data);
        return data;
    }

    private static Task<Rig> Start500(byte[] data) => StartAsync(data, Functions500, new Version(6, 82));

    private static Task<Rig> Start700(byte[] data, bool extended = false) =>
        StartAsync(data, extended ? FunctionsExt : Functions700, new Version(7, 19));

    [Fact]
    public async Task Access_kind_follows_SDK_version_and_supported_functions()
    {
        await using (var r = await Start500(new byte[16]))
            Assert.Equal(NvmAccessKind.Legacy500, r.Driver.NvmAccess);
        await using (var r = await Start700(new byte[16]))
            Assert.Equal(NvmAccessKind.Nvm700, r.Driver.NvmAccess);
        await using (var r = await Start700(new byte[16], extended: true))
            Assert.Equal(NvmAccessKind.Extended700, r.Driver.NvmAccess);
        await using (var r = await StartAsync(new byte[16], FunctionsExt, null!))
            Assert.Equal(NvmAccessKind.Extended700, r.Driver.NvmAccess); // SDK unknown: the function list decides
    }

    // ── 500 series ──────────────────────────────────────────────────────────

    [Fact]
    public async Task Backup_500_reads_the_whole_NVM_in_chunks_with_progress()
    {
        var data = Pattern(16 * 1024, 1);
        await using var r = await Start500(data);
        r.Nvm.MaxReadChunk = 100; // the controller returns less than asked: the chunk size follows
        var progress = new SyncProgress<(int Read, int Total)>();

        var backup = (await r.Driver.BackupNvmRawAsync(progress)).ValueOrThrow();

        Assert.Equal(data, backup);
        Assert.Equal(ZWaveDriver.DefaultNvmChunkSize500, r.Nvm.ReadLengths[0]);
        Assert.All(r.Nvm.ReadLengths.Skip(1).SkipLast(1), l => Assert.Equal(100, l));
        Assert.Equal((data.Length, data.Length), progress.Reports[^1]);
        Assert.Equal((data.Length + 99) / 100, progress.Reports.Count);
        Assert.True(progress.Reports.Zip(progress.Reports.Skip(1)).All(p => p.First.Read < p.Second.Read));
        Assert.Equal("RF off", r.Nvm.Log[0]);
        Assert.Equal("RF on", r.Nvm.Log[^1]);
        Assert.DoesNotContain("SoftReset", r.Nvm.Log); // only 700 series restart after a backup
    }

    [Fact]
    public async Task Backup_500_falls_back_to_48_byte_chunks_when_the_controller_returns_nothing()
    {
        var data = Pattern(16 * 1024, 2);
        await using var r = await Start500(data);
        r.Nvm.EmptyAbove = 48;

        var backup = (await r.Driver.BackupNvmRawAsync()).ValueOrThrow();

        Assert.Equal(data, backup);
        Assert.Equal([ZWaveDriver.DefaultNvmChunkSize500, 48], r.Nvm.ReadLengths.Take(2));
    }

    [Fact]
    public async Task Backup_500_with_unknown_size_is_not_supported()
    {
        await using var r = await Start500(new byte[16]);
        r.Nvm.SizeCode = NvmSize.Unknown;

        var backup = await r.Driver.BackupNvmRawAsync();

        Assert.True(backup.IsFailure);
        Assert.Equal(DeviceProtocolsErrors.NotSupported, backup.Error!.Code);
        Assert.Equal("RF on", r.Nvm.Log[^1]);
    }

    [Fact]
    public async Task Backup_and_restore_500_round_trip()
    {
        var original = Pattern(16 * 1024, 3);
        await using var r = await Start500((byte[])original.Clone());
        var backup = (await r.Driver.BackupNvmRawAsync()).ValueOrThrow();

        Pattern(16 * 1024, 4).CopyTo(r.Nvm.Data, 0); // the NVM changes after the backup
        r.Nvm.Log.Clear();
        var progress = new SyncProgress<(int Written, int Total)>();

        (await r.Driver.RestoreNvmRawAsync(backup, progress)).ThrowIfFailure();

        Assert.Equal(original, r.Nvm.Data);
        // Chunk size = what a 168-byte read returned, minus 5.
        Assert.Contains($"Write 0+{ZWaveDriver.DefaultNvmChunkSize500 - 5}", r.Nvm.Log);
        Assert.Equal((original.Length, original.Length), progress.Reports[^1]);
        Assert.Equal(["RF off", "GetNvmId"], r.Nvm.Log.Take(2));
        Assert.Equal(["RF on", "SoftReset", "GetControllerId"], r.Nvm.Log.TakeLast(3));
    }

    [Fact]
    public async Task Restore_500_pads_a_shortened_NVM_with_FF()
    {
        var nvm = new byte[16 * 1024];
        nvm[0] = 0x01; // current NVM uses 0x0200 bytes
        nvm[1] = 0xFF;
        nvm.AsSpan(2, 0x200 - 2).Fill(0x55);
        await using var r = await Start500(nvm);
        var shortened = new byte[0x100]; // first two bytes point to its last byte
        shortened[0] = 0x00;
        shortened[1] = 0xFF;
        shortened.AsSpan(2).Fill(0xAA);

        (await r.Driver.RestoreNvmRawAsync(shortened)).ThrowIfFailure();

        Assert.Equal(shortened, r.Nvm.Data.AsSpan(0, 0x100).ToArray());
        Assert.All(r.Nvm.Data.AsSpan(0x100, 0x100).ToArray(), b => Assert.Equal(0xFF, b));
    }

    [Fact]
    public async Task Restore_500_rejects_data_of_the_wrong_size()
    {
        await using var r = await Start500(new byte[16 * 1024]);

        var restored = await r.Driver.RestoreNvmRawAsync(new byte[1000]);

        Assert.True(restored.IsFailure);
        Assert.Equal(ZWaveErrors.NvmSizeMismatch, restored.Error!.Code);
        Assert.DoesNotContain(r.Nvm.Log, l => l.StartsWith("Write", StringComparison.Ordinal));
        Assert.DoesNotContain("SoftReset", r.Nvm.Log);
        Assert.Equal("RF on", r.Nvm.Log[^1]);
    }

    [Fact]
    public async Task External_NVM_byte_access_500()
    {
        await using var r = await Start500(new byte[16 * 1024]);

        (await r.Driver.ExternalNvmWriteByteAsync(0x123, 0x5A)).ThrowIfFailure();

        Assert.Equal(0x5A, (await r.Driver.ExternalNvmReadByteAsync(0x123)).ValueOrThrow());
        var id = (await r.Driver.GetNvmIdAsync()).ValueOrThrow();
        Assert.Equal(16 * 1024, id.ByteCount);
    }

    // ── 700 series ──────────────────────────────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Backup_and_restore_700_round_trip(bool extended)
    {
        var original = Pattern(4096, 5);
        original[^1] = 0x00; // not 0xFF: the last write is not trimmed
        await using var r = await Start700((byte[])original.Clone(), extended);
        var progress = new SyncProgress<(int Read, int Total)>();

        var backup = (await r.Driver.BackupNvmRawAsync(progress)).ValueOrThrow();

        Assert.Equal(original, backup);
        Assert.Equal((4096, 4096), progress.Reports[^1]);
        Assert.Equal((4096 + 199) / 200, progress.Reports.Count); // the fake returns at most 200 bytes
        Assert.Equal(["RF off", "Open"], r.Nvm.Log.Take(2));
        Assert.Equal(["Close", "SoftReset", "RF on"], r.Nvm.Log.TakeLast(3)); // 7.x needs a restart after reading
        Assert.False(r.Nvm.IsOpen);

        Pattern(4096, 6).CopyTo(r.Nvm.Data, 0);
        r.Nvm.Log.Clear();
        var written = new SyncProgress<(int Written, int Total)>();

        (await r.Driver.RestoreNvmRawAsync(backup, written)).ThrowIfFailure();

        Assert.Equal(original, r.Nvm.Data);
        Assert.Equal((4096, 4096), written.Reports[^1]);
        // Open, probe read, close, open again for writing, ..., close; then restart.
        Assert.Equal(["RF off", "Open", "Read 0+255", "Close", "Open", "Write 0+200"], r.Nvm.Log.Take(6));
        Assert.Equal(["Close", "RF on", "SoftReset", "GetControllerId"], r.Nvm.Log.TakeLast(4));
        Assert.False(r.Nvm.IsOpen);
    }

    [Fact]
    public async Task Restore_700_trims_trailing_FF_of_the_last_write()
    {
        var nvm = Pattern(1000, 7);
        await using var r = await Start700(nvm);
        var backup = Pattern(1000, 8);
        backup[989] = 0x00;
        backup.AsSpan(990).Fill(0xFF);

        (await r.Driver.RestoreNvmRawAsync(backup)).ThrowIfFailure();

        // Writes take what a read returns (200 bytes): the last write starts at 800 and loses its 10 trailing 0xFF.
        Assert.Contains("Write 800+190", r.Nvm.Log);
        Assert.Equal(backup.AsSpan(0, 990).ToArray(), r.Nvm.Data.AsSpan(0, 990).ToArray());
        Assert.Equal(nvm.AsSpan(990).ToArray(), r.Nvm.Data.AsSpan(990).ToArray()); // the fake kept its old tail
    }

    [Fact]
    public async Task Backup_700_follows_the_chunk_size_the_controller_returns()
    {
        var data = Pattern(1000, 9);
        await using var r = await Start700(data);
        r.Nvm.MaxReadChunk = 64;

        var backup = (await r.Driver.BackupNvmRawAsync()).ValueOrThrow();

        Assert.Equal(data, backup);
        Assert.Equal(255, r.Nvm.ReadLengths[0]);
        Assert.All(r.Nvm.ReadLengths.Skip(1).SkipLast(1), l => Assert.Equal(64, l));
    }

    [Fact]
    public async Task Backup_700_open_failure_turns_the_radio_back_on()
    {
        await using var r = await Start700(new byte[1000]);
        r.Nvm.OpenStatus = NvmOperationStatus.Error;

        var backup = await r.Driver.BackupNvmRawAsync();

        Assert.True(backup.IsFailure);
        Assert.Equal(ZWaveErrors.NvmFailed, backup.Error!.Code);
        Assert.Equal(["RF off", "Open", "RF on"], r.Nvm.Log);
    }

    [Theory]
    [InlineData(NvmOperationStatus.Error, "Could not read from the external NVM.")]
    [InlineData(NvmOperationStatus.OperationInterference, "Could not read from the external NVM: interference between read and write operation.")]
    public async Task Backup_700_read_error_closes_the_NVM(NvmOperationStatus status, string message)
    {
        await using var r = await Start700(Pattern(1000, 10), extended: true);
        r.Nvm.ReadErrorAt = 700;
        r.Nvm.ReadErrorStatus = status;
        var progress = new SyncProgress<(int Read, int Total)>();

        var backup = await r.Driver.BackupNvmRawAsync(progress);

        Assert.True(backup.IsFailure);
        Assert.Equal(ZWaveErrors.NvmFailed, backup.Error!.Code);
        Assert.Equal(message, backup.Error.Message);
        Assert.Equal([(200, 1000), (400, 1000), (600, 1000)], progress.Reports);
        Assert.Equal(["Close", "RF on"], r.Nvm.Log.TakeLast(2));
        Assert.DoesNotContain("SoftReset", r.Nvm.Log);
        Assert.False(r.Nvm.IsOpen);
    }

    [Fact]
    public async Task Restore_700_rejects_data_of_the_wrong_size_and_closes()
    {
        await using var r = await Start700(new byte[1000]);

        var restored = await r.Driver.RestoreNvmRawAsync(new byte[999]);

        Assert.True(restored.IsFailure);
        Assert.Equal(ZWaveErrors.NvmSizeMismatch, restored.Error!.Code);
        Assert.Equal(["RF off", "Open", "Close", "RF on"], r.Nvm.Log);
    }

    [Fact]
    public async Task Low_level_700_access_needs_open()
    {
        await using var r = await Start700(Pattern(300, 11));

        var notOpen = await r.Driver.ExternalNvmReadBuffer700Async(0, 10);
        Assert.Equal("Could not read from the external NVM: wrong operation requested.", notOpen.Error!.Message);

        Assert.Equal(300, (await r.Driver.ExternalNvmOpenAsync()).ValueOrThrow());
        var read = (await r.Driver.ExternalNvmReadBuffer700Async(290, 10)).ValueOrThrow();
        Assert.True(read.EndOfFile);
        Assert.Equal(r.Nvm.Data.AsSpan(290).ToArray(), read.Data.ToArray());
        (await r.Driver.ExternalNvmCloseAsync()).ThrowIfFailure();
    }

    [Fact]
    public async Task Only_one_NVM_or_network_operation_runs_at_a_time()
    {
        await using var r = await Start700(new byte[1000]);
        r.Nvm.Delay = TimeSpan.FromMilliseconds(20);
        var first = r.Driver.BackupNvmRawAsync();
        await WaitUntilAsync(() => r.Driver.IsNetworkBusy);

        var second = await r.Driver.BackupNvmRawAsync();

        Assert.Equal(DeviceProtocolsErrors.Busy, second.Error!.Code);
        Assert.Equal(1000, (await first).ValueOrThrow().Length);
        Assert.False(r.Driver.IsNetworkBusy);
    }

    // ── 500-series OTW ──────────────────────────────────────────────────────

    [Fact]
    public async Task Otw_500_writes_64_byte_blocks_checks_the_CRC_and_sets_the_new_image()
    {
        await using var r = await Start500(new byte[16 * 1024]);
        var image = Pattern(200, 12);
        var progress = new SyncProgress<(int Sent, int Total)>();

        (await r.Driver.FirmwareUpdateOtw500Async(image, progress)).ThrowIfFailure();

        Assert.Equal(image, r.Nvm.OtwRegion.AsSpan(0, 200).ToArray());
        Assert.True(r.Nvm.NewImage);
        Assert.Equal([(0, 4), (1, 4), (2, 4), (3, 4), (4, 4)], progress.Reports);
        Assert.Equal(
            ["OTW Init", "RF off", "OTW Write", "OTW Write", "OTW Write", "OTW Write", "OTW IsValidCrc16", "OTW SetNewImage", "RF on", "SoftReset", "GetControllerId"],
            r.Nvm.Log);
    }

    [Fact]
    public async Task Otw_500_invalid_CRC_does_not_set_the_new_image()
    {
        await using var r = await Start500(new byte[16 * 1024]);
        r.Nvm.OtwCrcValid = false;

        var result = await r.Driver.FirmwareUpdateOtw500Async(Pattern(100, 13));

        Assert.Equal(ZWaveErrors.OtwFailed, result.Error!.Code);
        Assert.False(r.Nvm.NewImage);
        Assert.Equal("RF on", r.Nvm.Log[^1]);
        Assert.DoesNotContain("SoftReset", r.Nvm.Log);
    }

    [Fact]
    public async Task Otw_500_unsupported_controller()
    {
        await using var r = await Start500(new byte[16 * 1024]);
        r.Nvm.OtwSupported = false;

        var result = await r.Driver.FirmwareUpdateOtw500Async(new byte[10]);

        Assert.Equal(DeviceProtocolsErrors.NotSupported, result.Error!.Code);
        Assert.Equal(["OTW Init"], r.Nvm.Log);
    }

    [Fact]
    public async Task Otw_is_not_supported_on_700_series()
    {
        await using var r = await Start700(new byte[100]);

        var result = await r.Driver.FirmwareUpdateOtw500Async(new byte[10]);

        Assert.Equal(DeviceProtocolsErrors.NotSupported, result.Error!.Code);
        Assert.Empty(r.Nvm.Log);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition());
    }
}
