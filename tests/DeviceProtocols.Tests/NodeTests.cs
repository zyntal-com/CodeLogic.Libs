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

/// <summary>Tier D: values, wake-up queue, node interview and network cache against the mock network.</summary>
public class NodeTests
{
    private static readonly ZWaveTimeouts Fast = new()
    {
        Ack = TimeSpan.FromMilliseconds(300),
        Response = TimeSpan.FromMilliseconds(500),
        SendDataCallback = TimeSpan.FromMilliseconds(1000),
        SendDataAbort = TimeSpan.FromMilliseconds(800),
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

    private static Task<Rig> StartAsync() => StartAsync(new ZWaveDriverOptions
    {
        ReportTimeout = TimeSpan.FromMilliseconds(300),
        NonceTimeout = TimeSpan.FromMilliseconds(300),
        SleepAfterIdle = TimeSpan.FromMilliseconds(200),
    });

    private static async Task<Rig> StartAsync(ZWaveDriverOptions options)
    {
        var fake = new FakeController();
        var network = new MockNetwork(fake);
        var host = new SerialApiHost(fake, Fast);
        (await host.StartAsync()).ThrowIfFailure();
        var driver = new ZWaveDriver(host, options);
        driver.Start(MockNetwork.HomeId, MockNetwork.ControllerId);
        return new Rig { Fake = fake, Network = network, Host = host, Driver = driver };
    }

    private static MockNode SwitchNode(ushort id) => new(id)
    {
        Nif = [CommandClasses.ManufacturerSpecific, CommandClasses.BinarySwitch],
        Handler = cc => cc switch
        {
            ManufacturerSpecificGet => [new ManufacturerSpecificReport(0x0060, 0x0015, 0x0001)],
            BinarySwitchGet => [new BinarySwitchReport(true)],
            _ => [],
        },
    };

    [Fact]
    public async Task Received_reports_update_values_and_raise_events()
    {
        await using var rig = await StartAsync();
        rig.Network.Add(new MockNode(5));
        var changed = new TaskCompletionSource<ValueChangedEventArgs>();
        rig.Driver.ValueChanged += e => changed.TrySetResult(e);

        rig.Network.SendToController(5, [0x25, 0x03, 0xFF]);

        var e = await changed.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(BinarySwitchCc.CurrentValue(), e.Id);
        Assert.Equal(true, e.Value);
        Assert.Equal(true, rig.Driver.Nodes[5].GetValue(BinarySwitchCc.CurrentValue()));
    }

    [Fact]
    public async Task Basic_reports_are_mapped_to_the_actuator_cc()
    {
        await using var rig = await StartAsync();
        rig.Network.Add(new MockNode(5));
        var node = rig.Driver.GetOrAddNode(5);
        node.SetCc(CommandClasses.BinarySwitch, new CcSupport(true));
        node.DeviceClass = new DeviceClass(0x04, 0x10, 0x01); // the generic class picks the target (zwave-js)
        var changed = new TaskCompletionSource<ValueChangedEventArgs>();
        rig.Driver.ValueChanged += e => changed.TrySetResult(e);

        rig.Network.SendToController(5, [0x20, 0x03, 0xFF]);

        var e = await changed.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(BinarySwitchCc.CurrentValue(), e.Id);
    }

    [Fact]
    public async Task Basic_is_not_mapped_by_supported_ccs_alone_and_basic_set_is_the_basic_state()
    {
        await using var rig = await StartAsync();
        rig.Network.Add(new MockNode(5));
        var node = rig.Driver.GetOrAddNode(5);
        node.SetCc(CommandClasses.BinarySensor, new CcSupport(true));
        node.DeviceClass = new DeviceClass(0x04, 0x21, 0x01); // multilevel sensor: no mapping target
        var changed = new List<ValueId>();
        rig.Driver.ValueChanged += e => { lock (changed) changed.Add(e.Id); };

        rig.Network.SendToController(5, [0x20, 0x01, 0xFF]); // Basic Set
        rig.Network.SendToController(5, [0x20, 0x03, 0x00]); // Basic Report
        await WaitUntilAsync(() => { lock (changed) return changed.Count >= 2; });
        Assert.Equal(0, Convert.ToInt32(node.GetValue(BasicCc.CurrentValue()))); // the report came last
        lock (changed) Assert.DoesNotContain(changed, id => id.CommandClass == CommandClasses.BinarySensor);
    }

    [Fact]
    public async Task Set_value_sends_the_set_and_updates_optimistically()
    {
        await using var rig = await StartAsync();
        var node = rig.Network.Add(new MockNode(2));

        (await rig.Driver.SetValueAsync(2, BinarySwitchCc.TargetValue(), true)).ThrowIfFailure();

        Assert.IsType<BinarySwitchSet>(Assert.Single(node.Received));
        Assert.Equal(true, rig.Driver.Nodes[2].GetValue(BinarySwitchCc.CurrentValue()));
    }

    [Fact]
    public async Task Poll_value_returns_the_reported_state()
    {
        await using var rig = await StartAsync();
        rig.Network.Add(new MockNode(2) { Handler = cc => cc is BinarySwitchGet ? [new BinarySwitchReport(false)] : [] });
        var v = (await rig.Driver.PollValueAsync(2, BinarySwitchCc.CurrentValue())).ValueOrThrow();
        Assert.Equal(false, v);
    }

    [Fact]
    public async Task Commands_for_a_sleeping_node_wait_for_its_wake_up_and_it_is_sent_back_to_sleep()
    {
        await using var rig = await StartAsync();
        var mock = rig.Network.Add(new MockNode(6)
        {
            Protocol = new NodeProtocolInfo { IsListening = false, IsRouting = true, SupportedDataRates = DataRates.Rate40k, HasSpecificDeviceClass = true },
            Handler = cc => cc is BatteryGet ? [new BatteryReport(55)] : [],
        });
        var node = rig.Driver.GetOrAddNode(6);
        node.Protocol = mock.Protocol;
        rig.Driver.SetStatus(node, NodeStatus.Asleep);

        var pending = rig.Driver.GetAsync(new BatteryGet { NodeId = 6 });
        await Task.Delay(200);
        Assert.False(pending.IsCompleted);
        Assert.Empty(mock.Frames);

        mock.WakeUp();
        var report = (await pending.WaitAsync(TimeSpan.FromSeconds(3))).ValueOrThrow();
        Assert.Equal(55, report.Level);

        await WaitUntilAsync(() => mock.Received.OfType<WakeUpNoMoreInformation>().Any());
        await WaitUntilAsync(() => node.Status == NodeStatus.Asleep);
        Assert.False(mock.Awake);
    }

    [Fact]
    public async Task Interview_of_a_listening_node_completes_and_stores_values()
    {
        await using var rig = await StartAsync();
        rig.Network.Add(SwitchNode(2));
        var ready = new TaskCompletionSource<ZWaveNode>();
        rig.Driver.NodeReady += n => ready.TrySetResult(n);

        (await rig.Driver.InterviewNodeAsync(2)).ThrowIfFailure();

        var node = rig.Driver.Nodes[2];
        Assert.Equal(InterviewStage.Complete, node.InterviewStage);
        Assert.Same(node, await ready.Task.WaitAsync(TimeSpan.FromSeconds(1)));
        Assert.True(node.Supports(CommandClasses.BinarySwitch));
        Assert.Equal(((ushort)0x0060, (ushort)0x0015, (ushort)0x0001), node.ProductIds);
        Assert.Equal(true, node.GetValue(BinarySwitchCc.CurrentValue()));
        Assert.Equal(SecurityClass.None, node.HighestSecurityClass);
        Assert.Equal(NodeStatus.Alive, node.Status);
    }

    [Fact]
    public async Task Reinterview_runs_a_ready_node_again_and_the_default_leaves_it_alone()
    {
        await using var rig = await StartAsync();
        var mock = rig.Network.Add(SwitchNode(2));
        (await rig.Driver.InterviewNodeAsync(2)).ThrowIfFailure();
        var asked = mock.Received.Count;

        await rig.Driver.InterviewAllAsync();
        Assert.Equal(asked, mock.Received.Count); // ready: nothing to do

        await rig.Driver.InterviewAllAsync(reinterview: true);
        Assert.True(mock.Received.Count > asked);
        Assert.Equal(InterviewStage.Complete, rig.Driver.Nodes[2].InterviewStage);
        Assert.Equal(true, rig.Driver.Nodes[2].GetValue(BinarySwitchCc.CurrentValue()));
    }

    [Fact]
    public async Task Skipping_sleeping_nodes_leaves_them_out_and_waiting_is_visible()
    {
        await using var rig = await StartAsync();
        rig.Network.Add(SwitchNode(2));
        var sleeper = rig.Network.Add(new MockNode(3)
        {
            Protocol = new NodeProtocolInfo { IsListening = false, IsRouting = true, SupportedDataRates = DataRates.Rate40k, HasSpecificDeviceClass = true },
            DeviceClass = new DeviceClass(0x04, 0x07, 0x01),
            Nif = [CommandClasses.Battery, CommandClasses.WakeUp],
            Handler = cc => cc switch
            {
                BatteryGet => [new BatteryReport(80)],
                WakeUpIntervalGet => [new WakeUpIntervalReport(3600, 1)],
                _ => [],
            },
        });
        rig.Driver.GetOrAddNode(2);
        rig.Driver.GetOrAddNode(3);

        await rig.Driver.InterviewAllAsync(skipSleeping: true);
        Assert.True(rig.Driver.Nodes[2].IsReady);
        Assert.False(rig.Driver.Nodes[3].IsReady);

        var all = rig.Driver.InterviewAllAsync();
        await Task.Delay(300);
        Assert.True(rig.Driver.Nodes[3].WaitingForWakeUp);
        sleeper.WakeUp();
        await all.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(rig.Driver.Nodes[3].WaitingForWakeUp);
        Assert.True(rig.Driver.Nodes[3].IsReady);
    }

    [Fact]
    public async Task A_sleeping_node_that_never_wakes_is_marked_dead_and_the_interview_continues_when_it_does()
    {
        await using var rig = await StartAsync(new ZWaveDriverOptions
        {
            ReportTimeout = TimeSpan.FromMilliseconds(300),
            SleepAfterIdle = TimeSpan.FromMilliseconds(200),
            WakeUpWaitFallback = TimeSpan.FromMilliseconds(400),
        });
        var sleeper = rig.Network.Add(new MockNode(3)
        {
            Protocol = new NodeProtocolInfo { IsListening = false, IsRouting = true, SupportedDataRates = DataRates.Rate40k, HasSpecificDeviceClass = true },
            DeviceClass = new DeviceClass(0x04, 0x07, 0x01),
            Nif = [CommandClasses.Battery, CommandClasses.WakeUp],
            Handler = cc => cc switch
            {
                BatteryGet => [new BatteryReport(80)],
                WakeUpIntervalGet => [new WakeUpIntervalReport(3600, 1)],
                _ => [],
            },
        });
        rig.Driver.GetOrAddNode(3);

        var r = await rig.Driver.InterviewNodeAsync(3).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(r.IsFailure);
        Assert.Equal(DeviceProtocolsErrors.Timeout, r.Error!.Code);
        Assert.Equal(NodeStatus.Dead, rig.Driver.Nodes[3].Status);
        Assert.False(rig.Driver.Nodes[3].WaitingForWakeUp);

        sleeper.WakeUp(); // it was only out of reach: the interview picks up where it stopped
        await WaitUntilAsync(() => rig.Driver.Nodes[3].IsReady);
        Assert.NotEqual(NodeStatus.Dead, rig.Driver.Nodes[3].Status);
    }

    [Fact]
    public async Task An_interview_that_is_cut_off_by_the_end_of_the_driver_is_not_complete()
    {
        var rig = await StartAsync();
        var node = rig.Driver.GetOrAddNode(5);
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Network.Add(new MockNode(5)
        {
            Nif = [CommandClasses.ManufacturerSpecific, CommandClasses.BinarySwitch, CommandClasses.Battery, CommandClasses.Security2],
            Handler = cc =>
            {
                if (cc is BinarySwitchGet) asked.TrySetResult(); // and no answer
                return cc is ManufacturerSpecificGet ? [new ManufacturerSpecificReport(0x0060, 0x0015, 0x0001)] : [];
            },
        });
        var ready = false;
        rig.Driver.NodeReady += _ => ready = true;
        var interview = rig.Driver.InterviewNodeAsync(5); // without a token, as an application may do
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await rig.DisposeAsync();

        Assert.Equal(DeviceProtocolsErrors.Cancelled, (await interview.WaitAsync(TimeSpan.FromSeconds(5))).Error!.Code);
        Assert.Equal(InterviewStage.NodeInfo, node.InterviewStage);
        Assert.False(ready);
    }

    [Fact]
    public async Task A_node_that_stops_answering_is_not_complete_and_its_interview_continues_when_it_is_back()
    {
        await using var rig = await StartAsync();
        var mock = SwitchNode(5);
        var answer = mock.Handler;
        mock.Handler = cc =>
        {
            if (cc is ManufacturerSpecificGet) mock.Acks = false; // unplugged after its first answer
            return answer(cc);
        };
        rig.Network.Add(mock);
        var node = rig.Driver.GetOrAddNode(5);

        var r = await rig.Driver.InterviewNodeAsync(5).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(DeviceProtocolsErrors.Timeout, r.Error!.Code);
        Assert.Equal((NodeStatus.Dead, false), (node.Status, node.IsReady));

        mock.Handler = answer;
        mock.Acks = true;
        mock.Send(new BasicReport(0xFF));
        await WaitUntilAsync(() => node.IsReady);
        Assert.Equal(true, node.GetValue(BinarySwitchCc.CurrentValue()));
    }

    [Fact]
    public async Task A_node_that_never_answers_is_dead()
    {
        await using var rig = await StartAsync();
        rig.Network.Add(SwitchNode(5)).Acks = false;
        rig.Network.Controller.OnRequest = Wrap(rig.Network.Controller.OnRequest!);
        var node = rig.Driver.GetOrAddNode(5);
        Assert.True((await rig.Driver.InterviewNodeAsync(5).WaitAsync(TimeSpan.FromSeconds(10))).IsFailure);
        Assert.Equal(NodeStatus.Dead, node.Status);

        // The node information request fails as well.
        static Func<CL.DeviceProtocols.Protocols.ZWave.Serial.SerialMessage, FakeController, Task> Wrap(Func<CL.DeviceProtocols.Protocols.ZWave.Serial.SerialMessage, FakeController, Task> inner) => (m, c) =>
        {
            if (m.Function != CL.DeviceProtocols.Protocols.ZWave.Serial.FunctionType.RequestNodeInfo) return inner(m, c);
            c.SendResponse(m.Function, 0x01);
            c.SendRequest(CL.DeviceProtocols.Protocols.ZWave.Serial.FunctionType.ApplicationUpdateRequest, 0x81, 0x00);
            return Task.CompletedTask;
        };
    }

    [Fact]
    public async Task The_wake_up_wait_is_a_few_wake_up_intervals_or_the_fallback()
    {
        await using var rig = await StartAsync();
        var node = rig.Driver.GetOrAddNode(3);
        Assert.Equal(TimeSpan.FromHours(24), rig.Driver.WakeUpTimeout(node));
        node.SetValue(WakeUpCc.WakeUpInterval, 3600);
        Assert.Equal(TimeSpan.FromHours(2), rig.Driver.WakeUpTimeout(node));
    }

    [Fact]
    public async Task Interview_of_a_sleeping_node_waits_for_wake_up()
    {
        await using var rig = await StartAsync();
        var mock = rig.Network.Add(new MockNode(6)
        {
            Protocol = new NodeProtocolInfo { IsListening = false, IsRouting = true, SupportedDataRates = DataRates.Rate40k, HasSpecificDeviceClass = true },
            DeviceClass = new DeviceClass(0x04, 0x07, 0x01),
            Nif = [CommandClasses.Battery, CommandClasses.WakeUp],
            Handler = cc => cc switch
            {
                BatteryGet => [new BatteryReport(80)],
                WakeUpIntervalGet => [new WakeUpIntervalReport(3600, 1)],
                _ => [],
            },
        });

        var interview = rig.Driver.InterviewNodeAsync(6);
        await WaitUntilAsync(() => interview.IsCompleted || (rig.Driver.Nodes.TryGetValue(6, out var n) && n.InterviewStage == InterviewStage.ProtocolInfo));
        if (interview.IsCompleted) Assert.Fail($"interview ended early: {(await interview).Error?.Message}");
        await Task.Delay(100);
        Assert.False(interview.IsCompleted);

        mock.WakeUp();
        (await interview.WaitAsync(TimeSpan.FromSeconds(10))).ThrowIfFailure();

        var node = rig.Driver.Nodes[6];
        Assert.Equal(InterviewStage.Complete, node.InterviewStage);
        Assert.True(node.IsSleeping);
        await WaitUntilAsync(() => mock.Received.OfType<WakeUpNoMoreInformation>().Any());
    }

    [Fact]
    public async Task A_sleeping_node_does_not_hold_up_the_listening_nodes_after_it()
    {
        await using var rig = await StartAsync();
        var sleeper = rig.Network.Add(new MockNode(3)
        {
            Protocol = new NodeProtocolInfo { IsListening = false, IsRouting = true, SupportedDataRates = DataRates.Rate40k, HasSpecificDeviceClass = true },
            DeviceClass = new DeviceClass(0x04, 0x07, 0x01),
            Nif = [CommandClasses.Battery, CommandClasses.WakeUp],
            Handler = cc => cc switch
            {
                BatteryGet => [new BatteryReport(80)],
                WakeUpIntervalGet => [new WakeUpIntervalReport(3600, 1)],
                _ => [],
            },
        });
        rig.Network.Add(SwitchNode(4));
        rig.Driver.GetOrAddNode(3);
        rig.Driver.GetOrAddNode(4);

        var all = rig.Driver.InterviewAllAsync();
        await WaitUntilAsync(() => rig.Driver.Nodes[4].IsReady);
        Assert.False(all.IsCompleted);
        Assert.False(rig.Driver.Nodes[3].IsReady);

        sleeper.WakeUp();
        await all.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(rig.Driver.Nodes[3].IsReady);
    }

    [Fact]
    public async Task Interview_order_follows_dependencies()
    {
        var node = new ZWaveNode(2);
        foreach (var cc in new[] { CommandClasses.MultilevelSwitch, CommandClasses.BinarySwitch, CommandClasses.Basic, CommandClasses.Security2 })
            node.SetCc(cc, new CcSupport(true));
        var order = NodeInterview.Order(node, 0);
        Assert.DoesNotContain(CommandClasses.Basic, order);
        Assert.DoesNotContain(CommandClasses.Security2, order);
        Assert.Contains(CommandClasses.BinarySwitch, order);
        foreach (var cc in order)
        {
            foreach (var dep in CcRegistry.Get(cc)!.Interviewer!.DependsOn.Where(order.Contains))
                Assert.True(order.ToList().IndexOf(dep) < order.ToList().IndexOf(cc), $"{dep} must come before {cc}");
        }
        await Task.CompletedTask;
    }

    [Fact]
    public void Network_cache_round_trips_a_node()
    {
        var node = new ZWaveNode(7)
        {
            Protocol = new NodeProtocolInfo { IsListening = false, IsRouting = true, SupportedDataRates = DataRates.Rate40k | DataRates.Rate100k, ProtocolVersion = 3, HasSpecificDeviceClass = true, SupportsSecurity = true },
            DeviceClass = new DeviceClass(4, 8, 6),
            InterviewStage = InterviewStage.Complete,
            ProductIds = (0x60, 0x15, 0x01),
        };
        node.SetCc(CommandClasses.ThermostatSetpoint, new CcSupport(true, Secure: true, Version: 3));
        node.SetCc(CommandClasses.BinarySwitch, new CcSupport(true), 2);
        node.SetSecurityClass(SecurityClass.S2Unauthenticated, true);
        node.SetSecurityClass(SecurityClass.S2AccessControl, false);
        node.SetValue(BinarySwitchCc.CurrentValue(2), true);
        node.SetValue(new ValueId(CommandClasses.Battery, 0, "level"), 80);
        node.SetValue(new ValueId(CommandClasses.ThermostatSetpoint, 0, "setpoint", "1"), 23.5);
        node.SetValue(new ValueId(CommandClasses.MultiChannel, 0, "endpointIndizes"), new byte[] { 1, 2 });
        node.SetValue(new ValueId(CommandClasses.MultiChannel, 1, "endpointCCs"), new[] { CommandClasses.BinarySwitch });
        node.SetValue(new ValueId(CommandClasses.Basic, 0, "duration"), new object()); // not cacheable: dropped

        var json = NetworkCache.Serialize(0xC0FFEE01, [node]);
        var restored = Assert.Single(NetworkCache.Deserialize(json, 0xC0FFEE01).ValueOrThrow());

        Assert.Equal(7, restored.Id);
        Assert.Equal(node.Protocol, restored.Protocol);
        Assert.Equal(node.DeviceClass, restored.DeviceClass);
        Assert.Equal(InterviewStage.Complete, restored.InterviewStage);
        Assert.Equal(node.ProductIds, restored.ProductIds);
        Assert.Equal(new CcSupport(true, Secure: true, Version: 3), restored.GetCc(CommandClasses.ThermostatSetpoint));
        Assert.True(restored.Supports(CommandClasses.BinarySwitch, 2));
        Assert.Equal(SecurityClass.S2Unauthenticated, restored.HighestSecurityClass);
        Assert.False(restored.HasSecurityClass(SecurityClass.S2AccessControl));
        Assert.Equal(true, restored.GetValue(BinarySwitchCc.CurrentValue(2)));
        Assert.Equal(80, restored.GetValue(new ValueId(CommandClasses.Battery, 0, "level")));
        Assert.Equal(23.5, restored.GetValue(new ValueId(CommandClasses.ThermostatSetpoint, 0, "setpoint", "1")));
        Assert.Equal(new byte[] { 1, 2 }, restored.GetValue(new ValueId(CommandClasses.MultiChannel, 0, "endpointIndizes")));
        Assert.Equal(new[] { CommandClasses.BinarySwitch }, restored.GetValue(new ValueId(CommandClasses.MultiChannel, 1, "endpointCCs")));
        Assert.False(restored.HasValue(new ValueId(CommandClasses.Basic, 0, "duration")));
        Assert.Equal(NodeStatus.Asleep, restored.Status);
    }

    [Fact]
    public void Network_cache_rejects_another_network()
    {
        var json = NetworkCache.Serialize(0xC0FFEE01, [new ZWaveNode(2)]);
        Assert.Equal(DeviceProtocolsErrors.FileInvalid, NetworkCache.Deserialize(json, 0x12345678).Error!.Code);
        Assert.Equal(DeviceProtocolsErrors.FileInvalid, NetworkCache.Deserialize("{not json", 0xC0FFEE01).Error!.Code);
    }

    [Fact]
    public async Task Interviewed_node_survives_a_restart_through_the_cache()
    {
        var path = Path.Combine(Path.GetTempPath(), $"zwave-cache-test-{Guid.NewGuid():N}.json");
        try
        {
            await using (var rig = await StartAsync())
            {
                rig.Network.Add(SwitchNode(2));
                (await rig.Driver.InterviewNodeAsync(2)).ThrowIfFailure();
                (await rig.Driver.SaveCacheAsync(path)).ThrowIfFailure();
            }
            await using (var rig = await StartAsync())
            {
                var mock = rig.Network.Add(SwitchNode(2));
                (await rig.Driver.LoadCacheAsync(path)).ThrowIfFailure();
                var node = rig.Driver.Nodes[2];
                Assert.True(node.IsReady);
                await rig.Driver.InterviewAllAsync();
                Assert.Empty(mock.Frames); // nothing re-interviewed
                Assert.Equal(true, node.GetValue(BinarySwitchCc.CurrentValue()));
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task The_controllers_own_associations_survive_a_restart()
    {
        var path = Path.Combine(Path.GetTempPath(), $"zwave-test-{Guid.NewGuid():N}.json");
        try
        {
            await using (var rig = await StartAsync())
            {
                var node = rig.Network.Add(new MockNode(5));
                rig.Driver.GetOrAddNode(5);
                var changes = 0;
                rig.Driver.ControllerAssociationsChanged += () => Interlocked.Increment(ref changes);
                node.Send(new MultiChannelAssociationSet(1, [], [new EndpointAddress(5, 2)]));
                node.Send(new MultiChannelAssociationSet(1, [], [new EndpointAddress(5, 2)]));
                node.Send(new AssociationSet(1, [6])); // full
                await WaitUntilAsync(() => rig.Driver.ControllerAssociations.Count == 1);
                await Task.Delay(100);
                Assert.Equal(1, changes);
                (await rig.Driver.SaveCacheAsync(path)).ThrowIfFailure();
            }
            await using (var rig = await StartAsync())
            {
                (await rig.Driver.LoadCacheAsync(path)).ThrowIfFailure();
                Assert.Equal([new ControllerAssociation(5, 2)], rig.Driver.ControllerAssociations);
                rig.Driver.RemoveNode(5);
                Assert.Empty(rig.Driver.ControllerAssociations);
                (await rig.Driver.SaveCacheAsync(path)).ThrowIfFailure();
                (await rig.Driver.LoadCacheAsync(path)).ThrowIfFailure();
                Assert.Empty(rig.Driver.ControllerAssociations);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    // ── Configuration parameters of old devices ─────────────────────────────

    /// <summary>A device with parameters 3 (2 bytes) and 7 (1 byte).</summary>
    private static async Task<(Rig Rig, MockNode Mock, ZWaveNode Node)> OldDeviceAsync(bool tellsTheFirst, byte version = 1)
    {
        var rig = await StartAsync(new ZWaveDriverOptions { ReportTimeout = TimeSpan.FromMilliseconds(150) });
        var mock = rig.Network.Add(new MockNode(5)
        {
            Handler = cc => cc switch
            {
                ConfigurationGet { Parameter: 3 } => [new ConfigurationReport(3, -300, 2)],
                ConfigurationGet { Parameter: 7 } => [new ConfigurationReport(7, 1, 1)],
                ConfigurationGet when tellsTheFirst => [new ConfigurationReport(3, -300, 2)],
                _ => [],
            },
        });
        var node = rig.Driver.GetOrAddNode(5);
        node.SetCc(CommandClasses.Configuration, new CcSupport(true, Version: version));
        return (rig, mock, node);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Parameters_of_old_devices_are_found_by_asking_for_each_number(bool tellsTheFirst)
    {
        var (rig, mock, node) = await OldDeviceAsync(tellsTheFirst);
        await using var _ = rig;
        var steps = new List<ConfigurationScanProgress>();

        var found = (await rig.Driver.ScanConfigurationParametersAsync(5, last: 9, progress: new Direct<ConfigurationScanProgress>(steps.Add))).ValueOrThrow();

        Assert.Equal(new Dictionary<int, int> { [3] = 2, [7] = 1 }, found);
        Assert.Equal(tellsTheFirst ? [1, 4, 5, 6, 7, 8, 9] : Enumerable.Range(1, 9), steps.Select(s => s.Parameter));
        Assert.Equal(2, steps[^1].Found);
        Assert.Equal(-300L, node.GetValue(ConfigurationCc.ParamValue(3)));
        Assert.True(node.GetMetadata(ConfigurationCc.ParamValue(3)) is { Writeable: true, Min: -32768, Max: 32767 });
        Assert.False(node.KeepAwake);

        // The size is known now, so a small value is written with the right one.
        (await rig.Driver.SetValueAsync(5, ConfigurationCc.ParamValue(3), 1)).ThrowIfFailure();
        await WaitUntilAsync(() => { lock (mock.Received) return mock.Received.Any(c => c is ConfigurationSet { Parameter: 3, ValueSize: 2 }); });
    }

    [Fact]
    public async Task A_scan_stops_for_new_devices_unreachable_nodes_and_when_cancelled()
    {
        var (rig, mock, node) = await OldDeviceAsync(false, version: 3);
        await using var _ = rig;
        Assert.Equal(DeviceProtocolsErrors.NotSupported, (await rig.Driver.ScanConfigurationParametersAsync(5)).Error!.Code);
        node.SetCc(CommandClasses.Configuration, new CcSupport(true, Version: 2));
        Assert.True((await rig.Driver.ScanConfigurationParametersAsync(5, 5, 4)).IsFailure);
        Assert.True((await rig.Driver.ScanConfigurationParametersAsync(99)).IsFailure);
        Assert.Empty(mock.Frames);

        using var cancel = new CancellationTokenSource();
        var stopped = await rig.Driver.ScanConfigurationParametersAsync(5, progress: new Direct<ConfigurationScanProgress>(p =>
        {
            if (p.Parameter == 5) cancel.Cancel();
        }), cancellationToken: cancel.Token);
        Assert.Equal(DeviceProtocolsErrors.Cancelled, stopped.Error!.Code);
        Assert.Equal(-300L, node.GetValue(ConfigurationCc.ParamValue(3)));

        mock.Acks = false;
        Assert.Equal(DeviceProtocolsErrors.Unreachable, (await rig.Driver.ScanConfigurationParametersAsync(5)).Error!.Code);
    }

    private sealed class Direct<T>(Action<T> action) : IProgress<T>
    {
        public void Report(T value) => action(value);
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
}
