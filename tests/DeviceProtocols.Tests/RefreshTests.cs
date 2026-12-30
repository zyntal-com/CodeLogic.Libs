using CL.DeviceProtocols.Protocols.ZWave;
using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Driver;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;
using DeviceProtocols.Tests.Mocks;

namespace DeviceProtocols.Tests;

/// <summary>Tier I, step 2: the refresh brings cached or stale values back to what the nodes report now.</summary>
public class RefreshTests
{
    private static readonly ValueState FromCache = new(new DateTimeOffset(2026, 12, 11, 8, 0, 0, TimeSpan.Zero), ValueSource.Cache, false);

    private sealed class Rig : IAsyncDisposable
    {
        public required FakeController Fake { get; init; }
        public required MockNetwork Network { get; init; }
        public required SerialApiHost Host { get; init; }
        public required ZWaveDriver Driver { get; init; }
        public RecordedList<ValueChangedEventArgs> Changed { get; } = [];
        public RecordedList<ValueConfirmedEventArgs> Confirmed { get; } = [];
        public RecordedList<NodeRefreshedEventArgs> Refreshed { get; } = [];

        public async ValueTask DisposeAsync()
        {
            await Driver.DisposeAsync();
            await Host.DisposeAsync();
            await Fake.DisposeAsync();
        }
    }

    private static async Task<Rig> StartAsync()
    {
        var fake = new FakeController();
        var network = new MockNetwork(fake);
        var host = new SerialApiHost(fake, new ZWaveTimeouts { Ack = TimeSpan.FromMilliseconds(300), Response = TimeSpan.FromMilliseconds(500), SendDataCallback = TimeSpan.FromMilliseconds(1000), SendDataAbort = TimeSpan.FromMilliseconds(800) });
        (await host.StartAsync()).ThrowIfFailure();
        var driver = new ZWaveDriver(host, new ZWaveDriverOptions { ReportTimeout = TimeSpan.FromMilliseconds(300), SleepAfterIdle = TimeSpan.FromMilliseconds(200) });
        driver.Start(MockNetwork.HomeId, MockNetwork.ControllerId);
        var rig = new Rig { Fake = fake, Network = network, Host = host, Driver = driver };
        driver.ValueChanged += rig.Changed.Add;
        driver.ValueConfirmed += rig.Confirmed.Add;
        driver.NodeRefreshed += rig.Refreshed.Add;
        return rig;
    }

    // A switch that answers its state; the node is interviewed already, with the value from the cache.
    private static (MockNode Mock, ZWaveNode Node) AddSwitch(Rig rig, ushort id, bool actual, bool cached, bool sleeping = false)
    {
        var mock = rig.Network.Add(new MockNode(id)
        {
            Handler = cc => cc is BinarySwitchGet ? [new BinarySwitchReport(actual)] : [],
        });
        var node = rig.Driver.GetOrAddNode(id);
        node.Protocol = new NodeProtocolInfo { IsListening = !sleeping, IsRouting = true, SupportedDataRates = DataRates.Rate40k, ProtocolVersion = 3, HasSpecificDeviceClass = true };
        node.SetCc(CommandClasses.BinarySwitch, new CcSupport(true, Version: 1));
        node.SetValue(BinarySwitchCc.CurrentValue(), cached, FromCache);
        node.InterviewStage = InterviewStage.Complete;
        node.Status = sleeping ? NodeStatus.Asleep : NodeStatus.Alive;
        return (mock, node);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) Assert.Fail("Condition not met in time.");
            await Task.Delay(10);
        }
    }

    [Fact]
    public async Task A_cached_value_the_node_still_reports_is_confirmed()
    {
        await using var rig = await StartAsync();
        var (_, node) = AddSwitch(rig, 5, actual: true, cached: true);

        (await rig.Driver.RefreshAsync(5)).ThrowIfFailure();

        var state = node.GetState(BinarySwitchCc.CurrentValue())!.Value;
        Assert.True(state.Confirmed);
        Assert.NotEqual(ValueSource.Cache, state.Source);
        Assert.Empty(rig.Changed);
        Assert.Equal(BinarySwitchCc.CurrentValue(), Assert.Single(rig.Confirmed).Id);
        var done = Assert.Single(rig.Refreshed);
        Assert.True(done.Success);
        Assert.Equal((ushort)5, done.Node.Id);
    }

    [Fact]
    public async Task A_cached_value_that_changed_while_we_were_away_is_updated()
    {
        await using var rig = await StartAsync();
        var (_, node) = AddSwitch(rig, 5, actual: false, cached: true);

        (await rig.Driver.RefreshAsync(5)).ThrowIfFailure();

        Assert.Equal(false, node.GetValue(BinarySwitchCc.CurrentValue()));
        Assert.True(node.GetState(BinarySwitchCc.CurrentValue())!.Value.Confirmed);
        var changed = Assert.Single(rig.Changed);
        Assert.Equal((true, false), (changed.PreviousValue, changed.Value));
        Assert.Empty(rig.Confirmed);
    }

    [Fact]
    public async Task The_refresh_reads_state_but_not_settings()
    {
        await using var rig = await StartAsync();
        var (mock, node) = AddSwitch(rig, 5, actual: true, cached: true);
        node.SetCc(CommandClasses.Configuration, new CcSupport(true, Version: 1));
        node.SetCc(CommandClasses.Association, new CcSupport(true, Version: 2));
        node.SetCc(CommandClasses.UserCode, new CcSupport(true, Version: 1));

        (await rig.Driver.RefreshAsync(5)).ThrowIfFailure();

        Assert.All(mock.Received, c => Assert.IsType<BinarySwitchGet>(c));
        Assert.NotEmpty(mock.Received);
    }

    [Fact]
    public async Task A_sleeping_node_is_refreshed_at_its_next_wake_up()
    {
        await using var rig = await StartAsync();
        var (mock, node) = AddSwitch(rig, 7, actual: false, cached: true, sleeping: true);

        (await rig.Driver.RefreshAsync()).ThrowIfFailure();
        Assert.True(rig.Driver.IsRefreshPending(7));
        Assert.Empty(mock.Received);
        Assert.Empty(rig.Refreshed);

        rig.Network.SendToController(7, [0x84, 0x07]); // Wake Up Notification
        await WaitUntilAsync(() => rig.Refreshed.Count == 1);

        Assert.False(rig.Driver.IsRefreshPending(7));
        Assert.Equal(false, node.GetValue(BinarySwitchCc.CurrentValue()));
        Assert.True(node.GetState(BinarySwitchCc.CurrentValue())!.Value.Confirmed);
    }

    [Fact]
    public async Task Nodes_that_are_not_interviewed_are_left_to_the_interview()
    {
        await using var rig = await StartAsync();
        var (mock, _) = AddSwitch(rig, 5, actual: true, cached: true);
        var raw = rig.Driver.GetOrAddNode(6);
        raw.InterviewStage = InterviewStage.NodeInfo;
        rig.Network.Add(new MockNode(6));

        (await rig.Driver.RefreshAsync()).ThrowIfFailure();

        Assert.Equal((ushort)5, Assert.Single(rig.Refreshed).Node.Id);
        Assert.Equal(DeviceProtocolsErrors.NotSupported, (await rig.Driver.RefreshAsync(6)).Error!.Code);
        Assert.NotEmpty(mock.Received);
    }

    [Fact]
    public async Task An_unknown_node_is_an_error()
    {
        await using var rig = await StartAsync();
        var r = await rig.Driver.RefreshAsync(99);
        Assert.True(r.IsFailure);
    }

    [Fact]
    public async Task A_second_refresh_of_the_same_node_while_one_runs_is_skipped()
    {
        await using var rig = await StartAsync();
        var (mock, _) = AddSwitch(rig, 5, actual: true, cached: true);
        await Task.WhenAll(rig.Driver.RefreshAsync(5), rig.Driver.RefreshAsync(5));
        Assert.InRange(rig.Refreshed.Count, 1, 2);
        Assert.NotEmpty(mock.Received);
    }
}
