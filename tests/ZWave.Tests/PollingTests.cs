using CL.ZWave;
using CL.ZWave.Cc;
using CL.ZWave.Cc.Application;
using CL.ZWave.Core;
using CL.ZWave.Devices;
using CL.ZWave.Devices.Files;
using CL.ZWave.Driver;
using CL.ZWave.Nodes;
using CL.ZWave.Serial.Host;
using ZWave.Tests.Mocks;

namespace ZWave.Tests;

/// <summary>Tier I, step 3: opt-in polling from the device file's "poll" list.</summary>
public class PollingTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);

    private static DeviceFile PollFile(int seconds) => DeviceFileReader.ReadDevice($$"""
        { "id": "test/poller", "manufacturer": "T", "name": "Poller", "match": [ { "manufacturerId": 1 } ],
          "poll": [ { "value": { "cc": "BinarySwitch", "property": "currentValue" }, "seconds": {{seconds}} } ] }
        """, "poll.json", []) ?? throw new InvalidOperationException("The test device file did not parse.");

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
        node.Device = new DeviceFileHandler(new DeviceEntry(PollFile(300), null));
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
