using CL.DeviceProtocols.Protocols.ZWave;
using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Management;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Driver;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;
using DeviceProtocols.Tests.Mocks;

namespace DeviceProtocols.Tests;

/// <summary>OTA firmware updates against a mock node that requests fragments, checks their CRC and reports the result.</summary>
public class FirmwareUpdateTests
{
    private static readonly ZWaveTimeouts Fast = new()
    {
        Ack = TimeSpan.FromMilliseconds(300),
        Response = TimeSpan.FromMilliseconds(500),
        SendDataCallback = TimeSpan.FromMilliseconds(1000),
        SendDataAbort = TimeSpan.FromMilliseconds(800),
    };

    private static readonly FirmwareUpdateOptions Quick = new()
    {
        InterviewAfterUpdate = false,
        RequestReportTimeout = TimeSpan.FromMilliseconds(500),
        FragmentRequestTimeout = TimeSpan.FromMilliseconds(500),
        StatusReportTimeout = TimeSpan.FromMilliseconds(500),
        WaitBetweenParts = TimeSpan.Zero,
    };

    private sealed class Rig : IAsyncDisposable
    {
        public required FakeController Fake { get; init; }
        public required MockNetwork Network { get; init; }
        public required SerialApiHost Host { get; init; }
        public required ZWaveDriver Driver { get; init; }

        public async ValueTask DisposeAsync()
        {
            await Driver.DisposeAsync();
            await Host.DisposeAsync();
            await Fake.DisposeAsync();
        }
    }

    private static async Task<Rig> StartAsync(ZWaveDriverOptions? options = null)
    {
        var fake = new FakeController();
        var network = new MockNetwork(fake);
        var host = new SerialApiHost(fake, Fast);
        (await host.StartAsync()).ThrowIfFailure();
        var driver = new ZWaveDriver(host, options ?? new ZWaveDriverOptions
        {
            ReportTimeout = TimeSpan.FromMilliseconds(300),
            NonceTimeout = TimeSpan.FromMilliseconds(300),
        });
        driver.Start(MockNetwork.HomeId, MockNetwork.ControllerId);
        return new Rig { Fake = fake, Network = network, Host = host, Driver = driver };
    }

    /// <summary>
    /// The node side of an OTA update (after zwave-js testing's firmware update behaviors): answers the meta data and the
    /// request, asks for <see cref="BatchSize"/> fragments at a time, checks each fragment's CRC and number, and reports
    /// the result after the last one (checksum of the whole image).
    /// </summary>
    private sealed class FirmwareNode
    {
        private readonly List<byte> _image = [];
        private int _next = 1;
        private int _batchLeft;

        public FirmwareNode(ushort id) => Node = new MockNode(id) { Nif = [CommandClasses.FirmwareUpdateMetaData], Handler = Handle };

        public MockNode Node { get; }
        public bool Upgradable { get; init; } = true;
        public ushort? MaxFragmentSize { get; init; }
        public IReadOnlyList<ushort> AdditionalFirmwareIds { get; init; } = [];
        public FirmwareUpdateRequestStatus Answer { get; init; } = FirmwareUpdateRequestStatus.Ok;
        public bool AnswerRequest { get; init; } = true;
        public bool RequestFragments { get; init; } = true;
        public byte BatchSize { get; init; } = 2;
        public ushort WaitTime { get; init; }

        public FirmwareUpdateRequestGet? Request { get; private set; }
        public RecordedList<FirmwareUpdateFragmentReport> Fragments { get; } = [];
        public byte[] Image => [.. _image];
        public bool AllChecksumsValid => Fragments.All(f => f.IsChecksumValid == true);

        private IEnumerable<CommandClass> Handle(CommandClass cc)
        {
            switch (cc)
            {
                case FirmwareUpdateMetaDataGet:
                    yield return new FirmwareUpdateMetaDataReport(0x0086, Upgradable)
                    {
                        FirmwareId = 0x0102,
                        MaxFragmentSize = MaxFragmentSize ?? 0,
                        AdditionalFirmwareIds = AdditionalFirmwareIds,
                        HardwareVersion = 1,
                        ContinuesToFunction = true,
                        SupportsActivation = false,
                        SupportsResuming = false,
                        SupportsNonSecureTransfer = false,
                    };
                    break;
                case FirmwareUpdateRequestGet get:
                    Request = get;
                    if (!AnswerRequest) yield break;
                    yield return new FirmwareUpdateRequestReport(Answer);
                    if (Answer == FirmwareUpdateRequestStatus.Ok && RequestFragments) yield return NextGet();
                    break;
                case FirmwareUpdateFragmentReport report:
                    lock (Fragments) Fragments.Add(report);
                    var expectedTotal = (Checksum: Request!.Checksum, FragmentSize: Request.FragmentSize!.Value);
                    if (report.ReportNumber != _next)
                    {
                        // A corrupted "last" fragment out of order: the controller aborted.
                        if (report.IsLast) yield return new FirmwareUpdateStatusReport(FirmwareUpdateStatus.ErrorTransmissionFailed);
                        yield break;
                    }
                    _image.AddRange(report.FirmwareData.ToArray());
                    _next++;
                    if (report.IsLast)
                    {
                        // A damaged image (e.g. the corrupted fragment of an abort) counts as a failed transmission.
                        var ok = Crc16.Compute(_image.ToArray()) == expectedTotal.Checksum;
                        yield return new FirmwareUpdateStatusReport(ok ? FirmwareUpdateStatus.OkRestartPending : FirmwareUpdateStatus.ErrorTransmissionFailed, WaitTime);
                        yield break;
                    }
                    if (--_batchLeft == 0) yield return NextGet();
                    break;
            }
        }

        private FirmwareUpdateFragmentGet NextGet()
        {
            _batchLeft = BatchSize;
            return new FirmwareUpdateFragmentGet(BatchSize, (ushort)_next);
        }
    }

    private static byte[] Image(int length) => [.. Enumerable.Range(0, length).Select(i => (byte)(i * 7))];

    [Fact]
    public async Task Update_sends_all_fragments_with_valid_crc_and_reports_success()
    {
        await using var rig = await StartAsync();
        var fw = new FirmwareNode(5);
        rig.Network.Add(fw.Node);
        var progress = new List<FirmwareUpdateProgress>();
        FirmwareUpdateResult? finished = null;
        rig.Driver.FirmwareUpdateProgressed += (_, p) => { lock (progress) progress.Add(p); };
        rig.Driver.FirmwareUpdateFinished += (_, r) => finished = r;
        var data = Image(100);

        var result = (await rig.Driver.UpdateFirmwareAsync(5, new FirmwareImage(data), Quick)).ValueOrThrow();

        Assert.True(result.Success);
        Assert.Equal(FirmwareUpdateStatus.OkRestartPending, result.Status);
        Assert.Equal(TimeSpan.FromSeconds(5), result.WaitTime); // no advertised wait time: at least 5 s
        Assert.Same(result, finished);
        // Non-secure, 46 bytes: 46 - CC header 2 - report number 2 - CRC 2 = 40 bytes per fragment.
        Assert.Equal((ushort)40, fw.Request!.FragmentSize);
        Assert.Equal(Crc16.Compute(data), fw.Request.Checksum);
        Assert.Equal((ushort)0x0102, fw.Request.FirmwareId);
        Assert.Equal((byte)0, fw.Request.FirmwareTarget);
        Assert.Equal((byte)1, fw.Request.HardwareVersion);
        Assert.Equal(3, fw.Fragments.Count);
        Assert.True(fw.AllChecksumsValid);
        Assert.Equal(data, fw.Image);
        Assert.True(fw.Fragments[^1].IsLast);
        Assert.Equal(100.0, progress[^1].Progress);
        Assert.Equal((3, 3), (progress[^1].SentFragments, progress[^1].TotalFragments));
        Assert.False(rig.Driver.IsFirmwareUpdateInProgress(5));
    }

    [Fact]
    public async Task Fragment_size_respects_the_node_limit()
    {
        await using var rig = await StartAsync();
        var fw = new FirmwareNode(5) { MaxFragmentSize = 16, BatchSize = 1 };
        rig.Network.Add(fw.Node);
        var data = Image(50);

        var result = (await rig.Driver.UpdateFirmwareAsync(5, new FirmwareImage(data), Quick)).ValueOrThrow();

        Assert.True(result.Success);
        Assert.Equal((ushort)16, fw.Request!.FragmentSize);
        Assert.Equal(4, fw.Fragments.Count);
        Assert.Equal(2, fw.Fragments[^1].FirmwareData.Length);
        Assert.Equal(data, fw.Image);
    }

    [Fact]
    public async Task A_wrong_image_checksum_is_a_failed_update()
    {
        await using var rig = await StartAsync();
        var fw = new FirmwareNode(5);
        rig.Network.Add(fw.Node);
        // The node finds the image damaged.
        FirmwareUpdateResult? finished = null;
        rig.Driver.FirmwareUpdateFinished += (_, r) => finished = r;
        var inner = fw.Node.Handler;
        fw.Node.Handler = cc => cc is FirmwareUpdateFragmentReport { IsLast: true }
            ? [new FirmwareUpdateStatusReport(FirmwareUpdateStatus.ErrorChecksum)]
            : inner(cc);

        var result = (await rig.Driver.UpdateFirmwareAsync(5, new FirmwareImage(Image(30)), Quick)).ValueOrThrow();

        Assert.False(result.Success);
        Assert.Equal(FirmwareUpdateStatus.ErrorChecksum, result.Status);
        Assert.False(result.ReInterview);
        Assert.Same(result, finished);
    }

    [Theory]
    [InlineData(FirmwareUpdateRequestStatus.ErrorBatteryLow, ZWaveErrors.FirmwareUpdateFailedToStart)]
    [InlineData(FirmwareUpdateRequestStatus.ErrorNotUpgradable, ZWaveErrors.FirmwareNotUpgradable)]
    [InlineData(FirmwareUpdateRequestStatus.ErrorFirmwareUpgradeInProgress, DeviceProtocolsErrors.Busy)]
    public async Task A_refused_request_is_an_error(FirmwareUpdateRequestStatus answer, string code)
    {
        await using var rig = await StartAsync();
        rig.Network.Add(new FirmwareNode(5) { Answer = answer }.Node);

        var result = await rig.Driver.UpdateFirmwareAsync(5, new FirmwareImage(Image(10)), Quick);

        Assert.True(result.IsFailure);
        Assert.Equal(code, result.Error!.Code);
        Assert.False(rig.Driver.IsFirmwareUpdateInProgress(5));
    }

    [Fact]
    public async Task Targets_are_checked_against_the_meta_data()
    {
        await using var rig = await StartAsync();
        rig.Network.Add(new FirmwareNode(5) { Upgradable = false, AdditionalFirmwareIds = [0x0201] }.Node);

        var r0 = await rig.Driver.UpdateFirmwareAsync(5, new FirmwareImage(Image(10)), Quick);
        Assert.Equal(ZWaveErrors.FirmwareNotUpgradable, r0.Error!.Code);
        var r2 = await rig.Driver.UpdateFirmwareAsync(5, new FirmwareImage(Image(10), FirmwareTarget: 2), Quick);
        Assert.Equal(ZWaveErrors.FirmwareTargetNotFound, r2.Error!.Code);
        var dup = await rig.Driver.UpdateFirmwareAsync(5, [new FirmwareImage(Image(10)), new FirmwareImage(Image(10), 0)], Quick);
        Assert.Equal(DeviceProtocolsErrors.Invalid, dup.Error!.Code);
    }

    [Fact]
    public async Task Additional_target_uses_its_firmware_id()
    {
        await using var rig = await StartAsync();
        var fw = new FirmwareNode(5) { AdditionalFirmwareIds = [0x0201] };
        rig.Network.Add(fw.Node);

        var result = (await rig.Driver.UpdateFirmwareAsync(5, new FirmwareImage(Image(10), FirmwareTarget: 1), Quick)).ValueOrThrow();

        Assert.True(result.Success);
        Assert.Equal((byte)1, fw.Request!.FirmwareTarget);
        Assert.Equal((ushort)0x0201, fw.Request.FirmwareId);
    }

    [Fact]
    public async Task No_answer_to_the_request_fails_to_start()
    {
        await using var rig = await StartAsync();
        rig.Network.Add(new FirmwareNode(5) { AnswerRequest = false }.Node);
        var result = await rig.Driver.UpdateFirmwareAsync(5, new FirmwareImage(Image(10)), Quick);
        Assert.Equal(ZWaveErrors.FirmwareUpdateFailedToStart, result.Error!.Code);
    }

    [Fact]
    public async Task A_node_that_stops_requesting_fragments_times_out()
    {
        await using var rig = await StartAsync();
        rig.Network.Add(new FirmwareNode(5) { RequestFragments = false }.Node);

        var result = (await rig.Driver.UpdateFirmwareAsync(5, new FirmwareImage(Image(10)), Quick)).ValueOrThrow();

        Assert.False(result.Success);
        Assert.Equal(FirmwareUpdateStatus.ErrorTimeout, result.Status);
    }

    [Fact]
    public async Task A_second_update_for_the_same_node_is_busy()
    {
        await using var rig = await StartAsync();
        rig.Network.Add(new FirmwareNode(5) { AnswerRequest = false }.Node);

        var first = rig.Driver.UpdateFirmwareAsync(5, new FirmwareImage(Image(10)), Quick);
        var second = await rig.Driver.UpdateFirmwareAsync(5, new FirmwareImage(Image(10)), Quick);

        Assert.Equal(DeviceProtocolsErrors.Busy, second.Error!.Code);
        Assert.True(rig.Driver.IsFirmwareUpdateInProgress(5));
        await first;
    }

    [Fact]
    public async Task Abort_during_the_transfer_makes_the_node_give_up()
    {
        await using var rig = await StartAsync();
        var fw = new FirmwareNode(5) { BatchSize = 1 };
        rig.Network.Add(fw.Node);
        Task<CodeLogic.Core.Results.Result>? abort = null;
        rig.Driver.FirmwareUpdateProgressed += (_, p) =>
        {
            if (p.SentFragments == 1) abort = rig.Driver.AbortFirmwareUpdateAsync(5);
        };

        var result = (await rig.Driver.UpdateFirmwareAsync(5, new FirmwareImage(Image(100)), Quick)).ValueOrThrow();

        Assert.False(result.Success);
        Assert.Equal(FirmwareUpdateStatus.ErrorTransmissionFailed, result.Status);
        Assert.NotNull(abort);
        Assert.False((await abort).IsFailure);
        // Fragment 1, then a corrupted "last" fragment instead of fragment 2.
        Assert.Equal(2, fw.Fragments.Count);
        Assert.True(fw.Fragments[1].IsLast);
        Assert.Equal(2, fw.Fragments[1].ReportNumber);
    }

    [Fact]
    public async Task Abort_before_the_transfer_stops_the_update()
    {
        await using var rig = await StartAsync();
        // The node never answers the meta data query, so the update is still preparing.
        rig.Network.Add(new MockNode(5));
        FirmwareUpdateResult? finished = null;
        rig.Driver.FirmwareUpdateFinished += (_, r) => finished = r;

        var update = rig.Driver.UpdateFirmwareAsync(5, new FirmwareImage(Image(10)), Quick);
        (await rig.Driver.AbortFirmwareUpdateAsync(5)).ThrowIfFailure();
        var result = (await update).ValueOrThrow();

        Assert.False(result.Success);
        Assert.Equal(FirmwareUpdateStatus.ErrorTransmissionFailed, result.Status);
        Assert.Same(result, finished);
    }

    [Fact]
    public async Task Abort_after_the_last_fragment_is_too_late()
    {
        await using var rig = await StartAsync();
        var fw = new FirmwareNode(5);
        rig.Network.Add(fw.Node);
        // The node takes its time with the verdict.
        var release = new TaskCompletionSource();
        var inner = fw.Node.Handler;
        fw.Node.Handler = cc =>
        {
            var replies = inner(cc).ToList();
            if (cc is FirmwareUpdateFragmentReport { IsLast: true })
            {
                _ = release.Task.ContinueWith(_ => fw.Node.Reply(replies[0], 0, SecurityClass.None), TaskScheduler.Default);
                return [];
            }
            return replies;
        };
        Task<CodeLogic.Core.Results.Result>? abort = null;
        rig.Driver.FirmwareUpdateProgressed += (_, p) =>
        {
            if (p.SentFragments == p.TotalFragments) abort = rig.Driver.AbortFirmwareUpdateAsync(5);
        };

        var update = rig.Driver.UpdateFirmwareAsync(5, new FirmwareImage(Image(10)), Quick with { StatusReportTimeout = TimeSpan.FromSeconds(5) });
        while (abort is null) await Task.Delay(10);
        var aborted = await abort;
        release.SetResult();
        var result = (await update).ValueOrThrow();

        Assert.Equal(ZWaveErrors.FirmwareUpdateAbortFailed, aborted.Error!.Code);
        Assert.True(result.Success);
    }

    [Fact]
    public async Task Multi_target_update_runs_the_parts_in_order()
    {
        await using var rig = await StartAsync();
        var requests = new List<FirmwareUpdateRequestGet>();
        // A fresh node state per part.
        var current = new FirmwareNode(5) { AdditionalFirmwareIds = [0x0201] };
        rig.Network.Add(new MockNode(5)
        {
            Handler = cc =>
            {
                if (cc is FirmwareUpdateRequestGet g)
                {
                    current = new FirmwareNode(5) { AdditionalFirmwareIds = [0x0201] };
                    requests.Add(g);
                }
                return current.Node.Handler(cc);
            },
        });
        var progress = new List<FirmwareUpdateProgress>();
        rig.Driver.FirmwareUpdateProgressed += (_, p) => { lock (progress) progress.Add(p); };

        var result = (await rig.Driver.UpdateFirmwareAsync(5, [new FirmwareImage(Image(50)), new FirmwareImage(Image(30), 1)], Quick)).ValueOrThrow();

        Assert.True(result.Success);
        Assert.Equal(new byte[] { 0, 1 }, requests.Select(r => r.FirmwareTarget!.Value));
        Assert.Equal((2, 2), (progress[^1].CurrentFile, progress[^1].TotalFiles));
        Assert.Equal(100.0, progress[^1].Progress);
    }

    [Fact]
    public async Task Capabilities_are_queried_and_cached()
    {
        await using var rig = await StartAsync();
        rig.Network.Add(new FirmwareNode(5) { AdditionalFirmwareIds = [0x0201, 0x0301] }.Node);

        var caps = (await rig.Driver.GetFirmwareUpdateCapabilitiesAsync(5)).ValueOrThrow();
        Assert.True(caps.FirmwareUpgradable);
        Assert.Equal(new byte[] { 0, 1, 2 }, caps.FirmwareTargets);
        Assert.True(caps.ContinuesToFunction);

        var cached = rig.Driver.GetFirmwareUpdateCapabilitiesCached(5);
        Assert.Equal(caps.FirmwareTargets, cached.FirmwareTargets);
        Assert.False(rig.Driver.GetFirmwareUpdateCapabilitiesCached(6).FirmwareUpgradable);
    }

    [Fact]
    public async Task Unexpected_fragment_request_is_answered_with_a_corrupted_last_fragment()
    {
        await using var rig = await StartAsync();
        var node = rig.Network.Add(new MockNode(5));
        node.Send(new FirmwareUpdateFragmentGet(1, 3));

        var report = await WaitForAsync(() => node.Received.OfType<FirmwareUpdateFragmentReport>().FirstOrDefault());
        Assert.True(report.IsLast);
        Assert.Equal(3, report.ReportNumber);
        Assert.Equal(40, report.FirmwareData.Length);
    }

    [Fact]
    public async Task Controller_reports_that_its_firmware_is_not_upgradable()
    {
        await using var rig = await StartAsync();
        var node = rig.Network.Add(new MockNode(5));
        node.Send(new FirmwareUpdateMetaDataGet());
        var meta = await WaitForAsync(() => node.Received.OfType<FirmwareUpdateMetaDataReport>().FirstOrDefault());
        Assert.False(meta.FirmwareUpgradable);
        Assert.Equal(0xFFFF, meta.ManufacturerId);

        node.Send(new FirmwareUpdateRequestGet(0xFFFF, 0, 0));
        var answer = await WaitForAsync(() => node.Received.OfType<FirmwareUpdateRequestReport>().FirstOrDefault());
        Assert.Equal(FirmwareUpdateRequestStatus.ErrorNotUpgradable, answer.Status);

        node.Send(new FirmwareUpdatePrepareGet(0xFFFF, 0, 0, 40, 0));
        var prepare = await WaitForAsync(() => node.Received.OfType<FirmwareUpdatePrepareReport>().FirstOrDefault());
        Assert.Equal(FirmwareDownloadStatus.ErrorNotDownloadable, prepare.Status);
    }

    [Fact]
    public async Task Net_payload_size_accounts_for_encapsulation()
    {
        await using var rig = await StartAsync(new ZWaveDriverOptions
        {
            NetworkKeys = new Dictionary<SecurityClass, byte[]> { [SecurityClass.S0Legacy] = new byte[16] },
        });
        var plain = rig.Driver.GetOrAddNode(5);
        var fcc = new FirmwareUpdateMetaDataGet { NodeId = 5 };
        Assert.Equal(46 - 2, rig.Driver.ComputeNetCcPayloadSize(plain, fcc));

        var secure = rig.Driver.GetOrAddNode(6);
        secure.SetSecurityClass(SecurityClass.S0Legacy, true);
        // zwave-js computeNetCCPayloadSize.test.ts
        Assert.Equal(46 - 20 - 2, rig.Driver.ComputeNetCcPayloadSize(secure, new FirmwareUpdateMetaDataGet { NodeId = 6 }));
        Assert.Equal(54 - 20 - 4 - 2, rig.Driver.ComputeNetCcPayloadSize(secure, new FirmwareUpdateMetaDataGet { NodeId = 6, EndpointIndex = 1 },
            transmitOptions: TransmitOptions.NoRoute));
        Assert.Equal(46 - 2, rig.Driver.ComputeNetCcPayloadSize(secure, new FirmwareUpdateMetaDataGet { NodeId = 6 }, ignoreEncapsulation: true));
    }

    [Theory]
    [InlineData(null, 5)]
    [InlineData((ushort)0, 5)]
    [InlineData((ushort)10, 15)]
    [InlineData((ushort)30, 40)]
    [InlineData((ushort)90, 120)]
    public void Conservative_wait_time(ushort? advertised, int expectedSeconds) =>
        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), ZWaveDriver.ConservativeWaitTimeAfterFirmwareUpdate(advertised));

    private static async Task<T> WaitForAsync<T>(Func<T?> probe) where T : class
    {
        for (var i = 0; i < 200; i++)
        {
            if (probe() is { } hit) return hit;
            await Task.Delay(10);
        }
        throw new TimeoutException("Nothing arrived.");
    }
}
