using CL.DeviceProtocols.Protocols.ZWave;
using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Management;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Driver;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;
using DeviceProtocols.Tests.Mocks;

namespace DeviceProtocols.Tests;

/// <summary>Tier I, step 4: pings for quiet nodes, dead nodes with back-off, unconfirmed values while dead.</summary>
public class HealthTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Quiet = TimeSpan.FromMinutes(60);

    private static async Task<(FakeController, SerialApiHost, ZWaveDriver, MockNode, ZWaveNode)> StartAsync()
    {
        var fake = new FakeController();
        var network = new MockNetwork(fake);
        var host = new SerialApiHost(fake, new ZWaveTimeouts { Ack = TimeSpan.FromMilliseconds(300), Response = TimeSpan.FromMilliseconds(500), SendDataCallback = TimeSpan.FromMilliseconds(1000), SendDataAbort = TimeSpan.FromMilliseconds(800) });
        (await host.StartAsync()).ThrowIfFailure();
        var driver = new ZWaveDriver(host, new ZWaveDriverOptions { ReportTimeout = TimeSpan.FromMilliseconds(300), SleepAfterIdle = TimeSpan.FromMilliseconds(200) });
        driver.Start(MockNetwork.HomeId, MockNetwork.ControllerId);
        var mock = network.Add(new MockNode(5) { Handler = cc => cc is BinarySwitchGet ? [new BinarySwitchReport(true)] : [] });
        var node = driver.GetOrAddNode(5);
        node.Protocol = new NodeProtocolInfo { IsListening = true, IsRouting = true, SupportedDataRates = DataRates.Rate40k, ProtocolVersion = 3, HasSpecificDeviceClass = true };
        node.SetCc(CommandClasses.BinarySwitch, new CcSupport(true, Version: 1));
        node.SetValue(BinarySwitchCc.CurrentValue(), true, new ValueState(T0, ValueSource.Report, true));
        node.InterviewStage = InterviewStage.Complete;
        node.Status = NodeStatus.Alive;
        return (fake, host, driver, mock, node);
    }

    [Fact]
    public async Task A_quiet_node_is_pinged_and_a_heard_node_is_not()
    {
        var (fake, host, driver, mock, node) = await StartAsync();
        await using var _ = driver; await using var __ = host; await using var ___ = fake;
        node.LastSeen = T0;

        Assert.Equal(0, await driver.CheckHealthAsync(T0.AddMinutes(30), Quiet, 5));
        Assert.Equal(1, await driver.CheckHealthAsync(T0.AddMinutes(61), Quiet, 5));
        Assert.Single(mock.Received.OfType<NoOperation>());
        Assert.Equal(NodeStatus.Alive, node.Status);
        Assert.Equal(0, await driver.CheckHealthAsync(T0.AddMinutes(90), Quiet, 5)); // pinged 29 minutes ago
    }

    [Fact]
    public async Task A_node_that_does_not_answer_is_dead_with_unconfirmed_values_and_back_off()
    {
        var (fake, host, driver, mock, node) = await StartAsync();
        await using var _ = driver; await using var __ = host; await using var ___ = fake;
        node.LastSeen = T0;
        mock.Acks = false;

        Assert.Equal(1, await driver.CheckHealthAsync(T0.AddMinutes(61), Quiet, 5));
        Assert.Equal(NodeStatus.Dead, node.Status);
        Assert.False(node.GetState(BinarySwitchCc.CurrentValue())!.Value.Confirmed);
        Assert.Equal(true, node.GetValue(BinarySwitchCc.CurrentValue())); // the value stays, only its trust drops

        var t = T0.AddMinutes(61);
        Assert.Equal(0, await driver.CheckHealthAsync(t.AddSeconds(30), Quiet, 5));  // back-off: 2 minutes after the first failure
        Assert.Equal(1, await driver.CheckHealthAsync(t.AddMinutes(2), Quiet, 5));
        Assert.Equal(0, await driver.CheckHealthAsync(t.AddMinutes(3), Quiet, 5));   // now 4 minutes
        Assert.Equal(1, await driver.CheckHealthAsync(t.AddMinutes(7), Quiet, 5));
    }

    [Fact]
    public async Task A_dead_node_that_answers_again_is_alive_and_refreshed()
    {
        var (fake, host, driver, mock, node) = await StartAsync();
        await using var _ = driver; await using var __ = host; await using var ___ = fake;
        var refreshed = new TaskCompletionSource<NodeRefreshedEventArgs>();
        driver.NodeRefreshed += e => refreshed.TrySetResult(e);
        node.LastSeen = T0;
        mock.Acks = false;
        await driver.CheckHealthAsync(T0.AddMinutes(61), Quiet, 5);
        Assert.Equal(NodeStatus.Dead, node.Status);

        mock.Acks = true;
        await driver.CheckHealthAsync(T0.AddMinutes(70), Quiet, 5);
        Assert.Equal(NodeStatus.Alive, node.Status);
        var e = await refreshed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(e.Success);
        Assert.True(node.GetState(BinarySwitchCc.CurrentValue())!.Value.Confirmed);
    }

    [Fact]
    public async Task Sleeping_nodes_and_the_controller_are_not_pinged()
    {
        var (fake, host, driver, mock, node) = await StartAsync();
        await using var _ = driver; await using var __ = host; await using var ___ = fake;
        node.Protocol = new NodeProtocolInfo { IsListening = false, IsRouting = true, SupportedDataRates = DataRates.Rate40k, ProtocolVersion = 3, HasSpecificDeviceClass = true };
        Assert.Equal(0, await driver.CheckHealthAsync(T0.AddHours(5), Quiet, 5));
        Assert.Empty(mock.Received);
    }
}
