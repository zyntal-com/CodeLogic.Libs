using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Management;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Devices;
using CL.DeviceProtocols.Catalog.Aeotec;
using CL.DeviceProtocols.Catalog.Everspring;
using DeviceProtocols.Tests.Mocks;
using static DeviceProtocols.Tests.DeviceHandlerTests;

namespace DeviceProtocols.Tests;

/// <summary>
/// Fixes for devices that do not follow the specification, with the real devices: Basic Set read as motion
/// (Aeotec MultiSensor 6), and the fixed setpoint encoding without Supervision (Everspring AC301).
/// </summary>
public class CompatTests
{
    private static MockNode MultiSensor(ushort id, ushort manufacturer = 0x0086) => new(id)
    {
        Nif = [CommandClasses.ManufacturerSpecific, CommandClasses.BinarySensor, CommandClasses.Basic],
        Handler = cc => cc switch
        {
            ManufacturerSpecificGet => [new ManufacturerSpecificReport(manufacturer, 0x0102, 0x0064)],
            BinarySensorGet => [new BinarySensorReport(false)],
            _ => [],
        },
    };

    private static MockNode Valve(ushort id, ushort manufacturer = 0x0060) => new(id)
    {
        Nif = [CommandClasses.ManufacturerSpecific, CommandClasses.Supervision],
        Handler = cc => cc switch
        {
            ManufacturerSpecificGet => [new ManufacturerSpecificReport(manufacturer, 0x0015, 0x0001)],
            _ => [],
        },
    };

    [Fact]
    public async Task Basic_set_from_the_MultiSensor_is_stored_as_motion()
    {
        await using var rig = await StartAsync();
        var mock = rig.Network.Add(MultiSensor(5));
        (await rig.Driver.InterviewNodeAsync(5)).ThrowIfFailure();
        var node = rig.Driver.Nodes[5];
        Assert.IsType<MultiSensor6>(node.Device);
        var events = new List<ValueId>();
        rig.Driver.ValueNotification += e => { lock (events) events.Add(e.Id); };

        mock.Send(new BasicSet(0xFF));
        await WaitUntilAsync(() => node.GetValue(BinarySensorCc.State(BinarySensorCc.AnyType)) is true);
        mock.Send(new BasicSet(0x00));
        await WaitUntilAsync(() => node.GetValue(BinarySensorCc.State(BinarySensorCc.AnyType)) is false);
        lock (events) Assert.DoesNotContain(BasicCc.Event(), events);
    }

    [Fact]
    public async Task Setpoints_go_to_the_AC301_as_precision_1_in_two_bytes_without_supervision()
    {
        await using var rig = await StartAsync();
        var mock = rig.Network.Add(Valve(4));
        (await rig.Driver.InterviewNodeAsync(4)).ThrowIfFailure();

        Assert.IsType<AC301>(rig.Driver.Nodes[4].Device);
        (await rig.Driver.SetValueAsync(4, ThermostatSetpointCc.Setpoint(1), 21.0)).ThrowIfFailure();
        lock (mock.Frames)
        {
            Assert.Contains(mock.Frames, f => f.SequenceEqual(new byte[] { 0x43, 0x01, 0x01, 0x22, 0x00, 0xD2 })); // 21.0 = 210, 2 bytes
            Assert.DoesNotContain(mock.Frames, f => f[0] == (byte)CommandClasses.Supervision);
        }
    }

    [Fact]
    public async Task Without_the_fix_setpoints_are_supervised_in_the_smallest_encoding()
    {
        await using var rig = await StartAsync();
        var mock = rig.Network.Add(Valve(4, manufacturer: 0x1234));
        (await rig.Driver.InterviewNodeAsync(4)).ThrowIfFailure();

        (await rig.Driver.SetValueAsync(4, ThermostatSetpointCc.Setpoint(1), 21.0)).ThrowIfFailure();
        lock (mock.Received) Assert.Contains(mock.Received, c => c is ThermostatSetpointSet);
        lock (mock.Frames)
        {
            var frame = Assert.Single(mock.Frames, f => f[0] == (byte)CommandClasses.Supervision);
            Assert.Equal(new byte[] { 0x43, 0x01, 0x01, 0x01, 0x15 }, frame[^5..]); // 21, precision 0, 1 byte
        }
    }

    private sealed class Remote : ZWavePart
    {
        public override DeviceQuirks Quirks { get; } = new() { BasicSet = BasicSetMeaning.Event };
    }

    [Fact]
    public async Task Event_mapping_reports_basic_set_as_an_event_even_with_an_actuator()
    {
        await using var rig = await StartAsync(TestDevice.ForPart(() => new Remote()));
        var mock = rig.Network.Add(new MockNode(9)
        {
            Nif = [CommandClasses.ManufacturerSpecific, CommandClasses.BinarySwitch],
            Handler = cc => cc switch
            {
                ManufacturerSpecificGet => [new ManufacturerSpecificReport(0x1234, 1, 1)],
                BinarySwitchGet => [new BinarySwitchReport(false)],
                _ => [],
            },
        });
        (await rig.Driver.InterviewNodeAsync(9)).ThrowIfFailure();
        var events = new List<(ValueId Id, object? Value)>();
        rig.Driver.ValueNotification += e => { lock (events) events.Add((e.Id, e.Value)); };

        mock.Send(new BasicSet(0xFF));
        await WaitUntilAsync(() => { lock (events) return events.Contains((BasicCc.Event(), 255)); });
        Assert.NotEqual(true, rig.Driver.Nodes[9].GetValue(BinarySwitchCc.CurrentValue()));
    }

    [Theory]
    [InlineData(21.0, null, null, new byte[] { 0x01, 0x15 })]
    [InlineData(21.0, 1, null, new byte[] { 0x22, 0x00, 0xD2 })]
    [InlineData(21.0, 1, 2, new byte[] { 0x22, 0x00, 0xD2 })]
    [InlineData(5.0, 1, 2, new byte[] { 0x22, 0x00, 0x32 })]
    [InlineData(5.0, 0, 4, new byte[] { 0x04, 0x00, 0x00, 0x00, 0x05 })]
    [InlineData(400.0, 1, 1, new byte[] { 0x22, 0x0F, 0xA0 })] // a size never truncates
    public void Float_encoding_honours_precision_and_size(double value, int? precision, int? size, byte[] expected)
    {
        var w = new PayloadWriter();
        w.WriteFloatWithScale(value, 0, precision, size);
        Assert.Equal(expected, w.ToArray());
    }

    [Fact]
    public void Float_encoding_gives_up_decimals_to_fit_4_bytes_and_refuses_what_never_fits()
    {
        var w = new PayloadWriter();
        w.WriteFloatWithScale(1000.0 / 3, 0); // 7 decimals would need more than 4 bytes; 6 fit
        Assert.Equal(new byte[] { 0xC4, 0x13, 0xDE, 0x43, 0x55 }, w.ToArray());
        Assert.Throws<ArgumentOutOfRangeException>(() => new PayloadWriter().WriteFloatWithScale(1000.0 / 3, 0, precision: 7));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PayloadWriter().WriteFloatWithScale(3e9, 0));
    }
}
