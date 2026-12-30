using CL.DeviceProtocols.Protocols.ZWave;
using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Devices;
using CL.DeviceProtocols.Protocols.ZWave.Driver;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;
using DeviceProtocols.Tests.Mocks;

namespace DeviceProtocols.Tests;

/// <summary>Tier I, step 3: opt-in polling of the values a device asks for.</summary>
public class PollingTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);

    private sealed class Poller : ZWavePart
    {
        public Poller() => PollEvery(BinarySwitchCc.CurrentValue(), TimeSpan.FromMinutes(5));
    }

    private static async Task<(FakeController, SerialApiHost, ZWaveDriver, MockNode, ZWaveNode)> StartAsync(bool sleeping = false)
    {
        var fake = new FakeController();
        var network = new MockNetwork(fake);
        var host = new SerialApiHost(fake, new ZWaveTimeouts { Ack = TimeSpan.FromMilliseconds(300), Response = TimeSpan.FromMilliseconds(500), SendDataCallback = TimeSpan.FromMilliseconds(1000), SendDataAbort = TimeSpan.FromMilliseconds(800) });
        (await host.StartAsync()).ThrowIfFailure();
        var driver = new ZWaveDriver(host, new ZWaveDriverOptions { ReportTimeout = TimeSpan.FromMilliseconds(300), SleepAfterIdle = TimeSpan.FromMilliseconds(200) });
        driver.Start(MockNetwork.HomeId, MockNetwork.ControllerId);
        var mock = network.Add(new MockNode(5) { Handler = cc => cc is BinarySwitchGet ? [new BinarySwitchReport(true)] : [] });
        var node = driver.GetOrAddNode(5);
        node.Protocol = new NodeProtocolInfo { IsListening = !sleeping, IsRouting = true, SupportedDataRates = DataRates.Rate40k, ProtocolVersion = 3, HasSpecificDeviceClass = true };
        node.SetCc(CommandClasses.BinarySwitch, new CcSupport(true, Version: 1));
        node.InterviewStage = InterviewStage.Complete;
        node.Status = sleeping ? NodeStatus.Asleep : NodeStatus.Alive;
        node.Link = new ZWaveLink(driver, node, null, new TestDevice(new Poller()));
        return (fake, host, driver, mock, node);
    }

    [Fact]
    public async Task A_value_that_was_never_updated_is_polled_then_left_alone_until_its_interval_passes()
    {
        var (fake, host, driver, mock, node) = await StartAsync();
        await using var _ = driver; await using var __ = host; await using var ___ = fake;

        var started = DateTimeOffset.UtcNow;
        Assert.Equal(1, await driver.PollDueAsync(started, 10));
        Assert.Single(mock.Received.OfType<BinarySwitchGet>());
        Assert.Equal(true, node.GetValue(BinarySwitchCc.CurrentValue()));

        // The reply is timestamped by the driver, so measure the interval from that report.
        var reported = node.GetState(BinarySwitchCc.CurrentValue())!.Value.UpdatedAt;
        Assert.Equal(0, await driver.PollDueAsync(reported.AddSeconds(200), 10));   // not due yet
        Assert.Equal(1, await driver.PollDueAsync(reported.AddSeconds(301), 10));   // due again
        Assert.Equal(2, mock.Received.OfType<BinarySwitchGet>().Count());
    }

    [Fact]
    public async Task A_value_updated_by_a_report_within_the_interval_is_not_polled()
    {
        var (fake, host, driver, mock, node) = await StartAsync();
        await using var _ = driver; await using var __ = host; await using var ___ = fake;
        node.SetValue(BinarySwitchCc.CurrentValue(), false, new ValueState(T0.AddSeconds(100), ValueSource.Report, true));

        Assert.Equal(0, await driver.PollDueAsync(T0.AddSeconds(250), 10)); // reported 150 s ago, interval 300 s
        Assert.Empty(mock.Received);
        Assert.Equal(1, await driver.PollDueAsync(T0.AddSeconds(401), 10));
    }

    [Fact]
    public async Task The_budget_limits_a_pass_and_sleeping_nodes_are_never_polled()
    {
        var (fake, host, driver, mock, node) = await StartAsync();
        await using var _ = driver; await using var __ = host; await using var ___ = fake;
        Assert.Equal(0, await driver.PollDueAsync(T0, 0));
        Assert.Empty(mock.Received);

        node.Protocol = new NodeProtocolInfo { IsListening = false, IsRouting = true, SupportedDataRates = DataRates.Rate40k, ProtocolVersion = 3, HasSpecificDeviceClass = true };
        Assert.Equal(0, await driver.PollDueAsync(T0, 10));
        Assert.Empty(mock.Received);
    }
}
