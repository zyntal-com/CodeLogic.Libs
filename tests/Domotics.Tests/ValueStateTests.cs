using CL.Domotics.Protocols.ZWave;
using CL.Domotics.Protocols.ZWave.Cc;
using CL.Domotics.Protocols.ZWave.Cc.Application;
using CL.Domotics.Protocols.ZWave.Core;
using CL.Domotics.Protocols.ZWave.Driver;
using CL.Domotics.Protocols.ZWave.Nodes;
using CL.Domotics.Protocols.ZWave.Serial.Host;
using Domotics.Tests.Mocks;

namespace Domotics.Tests;

/// <summary>Tier I, step 1: every stored value knows when it was set, where it came from and whether it is confirmed.</summary>
public class ValueStateTests
{
    private static readonly ValueId Level = new(CommandClasses.Battery, 0, "level");

    private sealed class Rig : IAsyncDisposable
    {
        public required FakeController Fake { get; init; }
        public required MockNetwork Network { get; init; }
        public required SerialApiHost Host { get; init; }
        public required ZWaveDriver Driver { get; init; }
        public RecordedList<ValueChangedEventArgs> Changed { get; } = [];
        public RecordedList<ValueConfirmedEventArgs> Confirmed { get; } = [];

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
        var host = new SerialApiHost(fake, new ZWaveTimeouts { Ack = TimeSpan.FromMilliseconds(300), Response = TimeSpan.FromMilliseconds(500) });
        (await host.StartAsync()).ThrowIfFailure();
        var driver = new ZWaveDriver(host, new ZWaveDriverOptions { ReportTimeout = TimeSpan.FromMilliseconds(300) });
        driver.Start(MockNetwork.HomeId, MockNetwork.ControllerId);
        var rig = new Rig { Fake = fake, Network = network, Host = host, Driver = driver };
        driver.ValueChanged += rig.Changed.Add;
        driver.ValueConfirmed += rig.Confirmed.Add;
        return rig;
    }

    [Fact]
    public async Task A_reported_value_is_confirmed_and_dated()
    {
        await using var rig = await StartAsync();
        var node = rig.Driver.GetOrAddNode(2);
        var before = DateTimeOffset.UtcNow;
        rig.Driver.StoreValue(node, new ValueUpdate(Level, 80));

        var state = node.GetState(Level)!.Value;
        Assert.True(state.Confirmed);
        Assert.Equal(ValueSource.Report, state.Source);
        Assert.InRange(state.UpdatedAt, before.AddSeconds(-1), DateTimeOffset.UtcNow.AddSeconds(1));
        Assert.InRange(state.Age(DateTimeOffset.UtcNow)!.Value, TimeSpan.Zero - TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5));
        var changed = Assert.Single(rig.Changed);
        Assert.Equal(ValueSource.Report, changed.Source);
        Assert.Empty(rig.Confirmed);
        Assert.Null(node.GetState(new ValueId(CommandClasses.Battery, 0, "other")));
    }

    [Fact]
    public void Views_carry_the_state_of_their_values()
    {
        var node = new ZWaveNode(2);
        var stamp = new DateTimeOffset(2026, 12, 11, 8, 0, 0, TimeSpan.Zero);
        node.SetValue(Level, 80, new ValueState(stamp, ValueSource.Cache, false));

        var bound = CL.Domotics.Protocols.ZWave.Devices.Views.ViewBuilder.Bind(node, Level);
        Assert.Equal(new ValueState(stamp, ValueSource.Cache, false), bound.State);
        Assert.Null(CL.Domotics.Protocols.ZWave.Devices.Views.ViewBuilder.Bind(node, new ValueId(CommandClasses.Battery, 0, "other")).State);
    }

    [Fact]
    public void Lists_of_supported_types_and_scales_survive_the_cache()
    {
        // The CCs store these as List<int>; without them a refresh after a restart cannot tell what to read.
        var node = new ZWaveNode(2);
        node.SetValue(MeterCc.SupportedScales(), new List<int> { 0, 2, 4 });
        node.SetValue(MultilevelSensorCc.SupportedSensorTypes(), new List<int> { 1, 5 });
        var json = NetworkCache.Serialize(0xC0FFEE01, [node]);
        var restored = Assert.Single(NetworkCache.Deserialize(json, 0xC0FFEE01).ValueOrThrow());

        Assert.Equal([0, 2, 4], Assert.IsAssignableFrom<IEnumerable<int>>(restored.GetValue(MeterCc.SupportedScales())));
        Assert.Equal([1, 5], Assert.IsAssignableFrom<IEnumerable<int>>(restored.GetValue(MultilevelSensorCc.SupportedSensorTypes())));
    }

    [Fact]
    public async Task Values_from_the_cache_stay_unconfirmed_until_the_node_reports_them()
    {
        var node = new ZWaveNode(2);
        var stamp = new DateTimeOffset(2026, 12, 11, 8, 0, 0, TimeSpan.Zero);
        node.SetValue(Level, 80, new ValueState(stamp, ValueSource.Report, true));
        var json = NetworkCache.Serialize(0xC0FFEE01, [node]);
        var restored = Assert.Single(NetworkCache.Deserialize(json, 0xC0FFEE01).ValueOrThrow());

        var cached = restored.GetState(Level)!.Value;
        Assert.Equal(new ValueState(stamp, ValueSource.Cache, false), cached);

        await using var rig = await StartAsync();
        var n = rig.Driver.GetOrAddNode(5);
        n.SetValue(Level, 80, cached);

        // The same value reported: confirmed, no change.
        rig.Driver.StoreValue(n, new ValueUpdate(Level, 80));
        Assert.True(n.GetState(Level)!.Value.Confirmed);
        Assert.Equal(ValueSource.Report, n.GetState(Level)!.Value.Source);
        Assert.Empty(rig.Changed);
        var confirmed = Assert.Single(rig.Confirmed);
        Assert.Equal((Level, (object?)80), (confirmed.Id, confirmed.Value));

        // Reporting it again is neither a change nor a new confirmation.
        rig.Driver.StoreValue(n, new ValueUpdate(Level, 80));
        Assert.Single(rig.Confirmed);

        // A different value is a change.
        n.SetValue(Level, 50, cached);
        rig.Driver.StoreValue(n, new ValueUpdate(Level, 80));
        Assert.Single(rig.Changed);
        Assert.Single(rig.Confirmed);
    }

    [Fact]
    public void The_cache_without_a_time_loads_as_unknown_age()
    {
        var node = new ZWaveNode(2);
        node.SetValue(Level, 80, new ValueState(DateTimeOffset.MinValue, ValueSource.Report, true));
        var json = NetworkCache.Serialize(0xC0FFEE01, [node]);
        Assert.DoesNotContain("updatedAt", json, StringComparison.Ordinal);
        var restored = Assert.Single(NetworkCache.Deserialize(json, 0xC0FFEE01).ValueOrThrow());
        var state = restored.GetState(Level)!.Value;
        Assert.Null(state.Age(DateTimeOffset.UtcNow));
        Assert.False(state.Confirmed);
    }

    [Fact]
    public async Task A_value_set_by_a_command_is_unconfirmed_until_the_node_reports_it()
    {
        await using var rig = await StartAsync();
        rig.Network.Add(new MockNode(2));
        var node = rig.Driver.GetOrAddNode(2);
        var target = BinarySwitchCc.TargetValue();
        var current = BinarySwitchCc.CurrentValue();

        (await rig.Driver.SetValueAsync(2, target, true)).ThrowIfFailure();
        var set = node.GetState(current)!.Value;
        Assert.Equal(ValueSource.Set, set.Source);
        Assert.False(set.Confirmed);
        Assert.Equal(ValueSource.Set, rig.Changed.Last().Source);

        rig.Driver.StoreValue(node, new ValueUpdate(current, true));
        Assert.True(node.GetState(current)!.Value.Confirmed);
        Assert.Equal(current, Assert.Single(rig.Confirmed).Id);
    }

    [Fact]
    public void Removing_a_value_removes_its_state()
    {
        var node = new ZWaveNode(2);
        node.SetValue(Level, 80);
        Assert.NotNull(node.GetState(Level));
        node.RemoveValue(Level);
        Assert.Null(node.GetState(Level));
    }
}
