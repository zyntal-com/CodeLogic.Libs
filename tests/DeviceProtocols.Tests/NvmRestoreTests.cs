using CL.DeviceProtocols.Protocols.ZWave;
using CL.DeviceProtocols.Protocols.ZWave.Driver;
using CL.DeviceProtocols.Protocols.ZWave.Nvm;
using CL.DeviceProtocols.Protocols.ZWave.Serial;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Nvm;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;
using CodeLogic.Core.Results;
using DeviceProtocols.Tests.Mocks;

namespace DeviceProtocols.Tests;

/// <summary>Restoring a foreign backup and changing single values on a controller (<see cref="FakeNvm"/>).</summary>
public class NvmRestoreTests
{
    private static readonly ZWaveTimeouts Fast = new()
    {
        Ack = TimeSpan.FromMilliseconds(300),
        Response = TimeSpan.FromMilliseconds(500),
        SerialApiStarted = TimeSpan.FromMilliseconds(500),
    };

    private sealed class Rig : IAsyncDisposable
    {
        public required FakeController Fake { get; init; }
        public required FakeNvm Nvm { get; init; }
        public required SerialApiHost Host { get; init; }
        public required ZWaveDriver Driver { get; init; }

        public IEnumerable<string> Writes => Nvm.Log.Where(l => l.StartsWith("Write", StringComparison.Ordinal));

        public async ValueTask DisposeAsync()
        {
            await Driver.DisposeAsync();
            await Host.DisposeAsync();
            await Fake.DisposeAsync();
        }
    }

    private static async Task<Rig> StartAsync(byte[] data, Version sdk, params FunctionType[] functions)
    {
        var fake = new FakeController();
        var nvm = new FakeNvm(data);
        nvm.Attach(fake);
        var host = new SerialApiHost(fake, Fast);
        (await host.StartAsync()).ThrowIfFailure();
        host.Context.SdkVersion = sdk;
        host.Context.SupportedFunctions = new HashSet<FunctionType>(functions)
        {
            FunctionType.SetRFReceiveMode, FunctionType.SoftReset, FunctionType.GetControllerId, FunctionType.GetControllerVersion,
        };
        return new Rig { Fake = fake, Nvm = nvm, Host = host, Driver = new ZWaveDriver(host, logger: new TestLogger()) };
    }

    private static Task<Rig> Start700(byte[] data, bool extended = false) => StartAsync(data, new Version(7, 21),
        extended ? [FunctionType.NvmOperations, FunctionType.ExtendedNvmOperations] : [FunctionType.NvmOperations]);

    // The image is shorter than the NVM; the rest was never written.
    private static Task<Rig> Start500(byte[] image)
    {
        var data = new byte[16 * 1024];
        data.AsSpan().Fill(0xFF);
        image.CopyTo(data, 0);
        return StartAsync(data, new Version(6, 82), FunctionType.GetNvmId, FunctionType.ExtNvmReadLongBuffer, FunctionType.ExtNvmWriteLongBuffer);
    }

    private static byte[] Image700(uint homeId = 0xC0FFEE01, string sdk = "7.21.0", bool shared = false)
    {
        var sample = NvmConverterTests.Sample700();
        return NvmConverter.Write700(sample with
        {
            Meta = new Nvm3Meta { SharedFileSystem = shared },
            Controller = sample.Controller with { HomeId = homeId },
        }, sdk).ValueOrThrow();
    }

    private static byte[] Image500(uint homeId = 0xC0FFEE01)
    {
        var sample = NvmConverterTests.Sample500();
        return NvmConverter.Write500(sample with { Controller = sample.Controller with { OwnHomeId = homeId } }, "6.07").ValueOrThrow();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_500_series_backup_is_converted_for_an_800_series_controller(bool extended)
    {
        var present = Image700(homeId: 1, shared: true);
        var backup = Image500();
        await using var r = await Start700((byte[])present.Clone(), extended);

        (await r.Driver.RestoreNvmAsync(backup)).ThrowIfFailure();

        Assert.Equal(NvmConverter.Migrate(backup, present).ValueOrThrow(), r.Nvm.Data);
        Assert.Equal(0xC0FFEE01u, NvmConverter.Read700(r.Nvm.Data).ValueOrThrow().Controller.HomeId);
        Assert.Equal(["RF off", "Open"], r.Nvm.Log.Take(2));
        Assert.Equal(["Close", "RF on", "SoftReset", "GetControllerId"], r.Nvm.Log.TakeLast(4));
        Assert.False(r.Nvm.IsOpen);
    }

    [Fact]
    public async Task An_800_series_backup_is_converted_for_a_500_series_controller()
    {
        await using var r = await Start500(Image500(homeId: 1));

        (await r.Driver.RestoreNvmAsync(Image700(shared: true))).ThrowIfFailure();

        var restored = NvmConverter.Read500(r.Nvm.Data).ValueOrThrow();
        Assert.Equal(0xC0FFEE01u, restored.Controller.OwnHomeId);
        Assert.Equal([1, 2, 7], restored.Nodes.Keys); // the static library has no virtual nodes
        Assert.Equal(["RF on", "SoftReset", "GetControllerId"], r.Nvm.Log.TakeLast(3));
    }

    [Fact]
    public async Task Options_and_progress_are_passed_on()
    {
        await using var r = await Start700(Image700(homeId: 1));
        var read = new RecordedList<(int, int)>();
        var written = new RecordedList<(int, int)>();

        (await r.Driver.RestoreNvmAsync(Image700(), new SyncProgress(read), new SyncProgress(written), new NvmMigrateOptions { PreserveNeighbors = false })).ThrowIfFailure();

        Assert.All(NvmConverter.Read700(r.Nvm.Data).ValueOrThrow().Nodes.Values, n => Assert.Empty(n.Info?.Neighbors ?? []));
        Assert.Equal((0xC000, 0xC000), read[^1]);
        Assert.Equal((0xC000, 0xC000), written[^1]);
    }

    private sealed class SyncProgress(RecordedList<(int, int)> reports) : IProgress<(int, int)>
    {
        public void Report((int, int) value) => reports.Add(value);
    }

    [Fact]
    public async Task Nothing_is_written_when_the_backup_cannot_be_converted()
    {
        var present = Image700();
        await using var r = await Start700((byte[])present.Clone());

        var restored = await r.Driver.RestoreNvmAsync(new byte[1000]);

        Assert.Equal(ZWaveErrors.NvmNotSupported, restored.Error!.Code);
        Assert.Equal(present, r.Nvm.Data);
        Assert.Empty(r.Writes);
        Assert.Equal(["Close", "SoftReset", "RF on"], r.Nvm.Log.TakeLast(3)); // the NVM was read
        Assert.False(r.Driver.IsNetworkBusy);
        Assert.Equal(ZWaveErrors.NvmSizeMismatch, (await r.Driver.RestoreNvmAsync(ReadOnlyMemory<byte>.Empty)).Error!.Code);
    }

    [Fact]
    public async Task Nothing_is_written_when_the_present_NVM_cannot_be_read()
    {
        await using var r = await Start700(Image700());
        r.Nvm.ReadErrorAt = 20000;

        Assert.Equal(ZWaveErrors.NvmFailed, (await r.Driver.RestoreNvmAsync(Image500())).Error!.Code);

        Assert.Empty(r.Writes);
        Assert.Equal(["Close", "RF on"], r.Nvm.Log.TakeLast(2));
    }

    [Fact]
    public async Task Nothing_is_written_when_the_restore_is_cancelled_while_reading()
    {
        var present = Image700();
        await using var r = await Start700((byte[])present.Clone());
        using var cts = new CancellationTokenSource();
        var reports = new RecordedList<(int, int)>();

        var restored = await r.Driver.RestoreNvmAsync(Image500(), new CancelOnReport(cts), cancellationToken: cts.Token);

        Assert.True(restored.IsFailure);
        Assert.Equal(present, r.Nvm.Data);
        Assert.Empty(r.Writes);
        Assert.Equal("RF on", r.Nvm.Log[^1]);
        Assert.False(r.Nvm.IsOpen);
    }

    private sealed class CancelOnReport(CancellationTokenSource cts) : IProgress<(int, int)>
    {
        public void Report((int, int) value) => cts.Cancel();
    }

    // ── Changes to single values ────────────────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_edit_only_writes_what_changed_700(bool extended)
    {
        var present = Image700();
        await using var r = await Start700((byte[])present.Clone(), extended);
        var expected = NvmEditor.Open(present).ValueOrThrow();
        expected.Set(NvmProperties.HomeId, 0x01020304u).ThrowIfFailure();
        expected.Commit().ThrowIfFailure();

        (await r.Driver.EditNvmAsync(e => e.Set(NvmProperties.HomeId, 0x01020304u))).ThrowIfFailure();

        Assert.Equal(expected.ToArray(), r.Nvm.Data);
        // One file is appended: 4 bytes header, 22 bytes controller information, filled up to whole words.
        Assert.EndsWith("+28", Assert.Single(r.Writes), StringComparison.Ordinal);
        Assert.Equal(["Close", "RF on", "SoftReset", "GetControllerId"], r.Nvm.Log.TakeLast(4));
    }

    [Fact]
    public async Task Edits_that_erase_pages_leave_the_same_NVM_and_never_end_a_write_at_a_page()
    {
        await using var r = await Start700(Image700());
        var expected = NvmEditor.Open(r.Nvm.Data).ValueOrThrow();
        for (var i = 0; i < 40; i++)
        {
            var data = new byte[500];
            new Random(i).NextBytes(data);
            Result Edit(NvmEditor e) => e.Set(NvmProperties.ApplicationData, data);
            Edit(expected).ThrowIfFailure();
            expected.Commit().ThrowIfFailure();
            r.Nvm.Log.Clear();

            (await r.Driver.EditNvmAsync(Edit)).ThrowIfFailure();

            // The fake does not erase, so the trimmed end of an erased page can keep old bytes. The files must be right.
            var actual = NvmEditor.Open(r.Nvm.Data).ValueOrThrow();
            Assert.Equal(data, actual.Get(NvmProperties.ApplicationData).ValueOrThrow());
            var ends = r.Writes.Select(w => w["Write ".Length..].Split('+').Sum(int.Parse)).ToList();
            // Some firmware erases the page after such a write. Only a complete restore may do that, it writes that page next.
            if (ends.Count < 0xC000 / 255) Assert.DoesNotContain(ends, end => end % 2048 == 0);
        }
    }

    [Fact]
    public async Task An_edit_writes_single_entries_500()
    {
        await using var r = await Start500(Image500());

        (await r.Driver.EditNvmAsync(e => e.Set(NvmProperties.LastNodeId, (byte)99))).ThrowIfFailure();

        Assert.EndsWith("+1", Assert.Single(r.Writes), StringComparison.Ordinal);
        Assert.Equal(99, NvmConverter.Read500(r.Nvm.Data).ValueOrThrow().Controller.LastNodeId);
    }

    [Fact]
    public async Task A_failed_or_empty_edit_writes_nothing()
    {
        await using var r = await Start700(Image700());

        var failed = await r.Driver.EditNvmAsync(e =>
        {
            e.Set(NvmProperties.HomeId, 5u).ThrowIfFailure();
            return e.Set(NvmProperties.WatchdogStarted, (byte)1);
        });
        Assert.Equal(ZWaveErrors.NvmNotSupported, failed.Error!.Code);
        (await r.Driver.EditNvmAsync(_ => Result.Success())).ThrowIfFailure();
        await Assert.ThrowsAsync<InvalidOperationException>(() => r.Driver.EditNvmAsync(_ => throw new InvalidOperationException()));

        Assert.Empty(r.Writes);
        Assert.Equal(["SoftReset", "RF on"], r.Nvm.Log.TakeLast(2));
        Assert.False(r.Driver.IsNetworkBusy);
    }
}
