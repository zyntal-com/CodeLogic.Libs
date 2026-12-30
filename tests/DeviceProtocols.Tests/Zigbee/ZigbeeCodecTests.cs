using CL.DeviceProtocols.Protocols.Zigbee;
using CL.DeviceProtocols.Protocols.Zigbee.Adapters;
using CL.DeviceProtocols.Protocols.Zigbee.Core;
using CL.DeviceProtocols.Protocols.Zigbee.Devices;
using CL.DeviceProtocols.Protocols.Zigbee.Driver;
using CL.DeviceProtocols.Protocols.Zigbee.Library;
using CL.DeviceProtocols.Protocols.Zigbee.Zcl;
using CL.DeviceProtocols.Protocols.Zigbee.Zdo;
using CodeLogic.Core.Results;

namespace DeviceProtocols.Tests.Zigbee;

/// <summary>The bytes of Zigbee, against examples of others where there are any.</summary>
public class ZigbeeCodecTests
{
    private static byte[] Hex(string s) => Convert.FromHexString(s.Replace(" ", ""));

    // The example of the Zigbee specification (Base Device Behavior, 10.1): an install code, its check sum and its key.
    [Fact]
    public void An_install_code_gives_the_key_of_the_specification()
    {
        var code = Hex("83FED3407A939723A5C639B26916D505");
        Assert.Equal(0xB5C3, ZigbeeCrypto.Crc16X25(code));
        Assert.Equal(Hex("66B6900981E1EE3CA4206B6B861C02BB"), ZigbeeCrypto.InstallCodeKey("83FE D340 7A93 9723 A5C6 39B2 6916 D505 C3B5").ValueOrThrow());
        Assert.Equal(ZigbeeErrors.InstallCodeInvalid, ZigbeeCrypto.InstallCodeKey("83FE D340 7A93 9723 A5C6 39B2 6916 D505 C3B6").Error!.Code);
    }

    [Theory]
    [InlineData("Z:000D6F00114F7A3B$I:83FED3407A939723A5C639B26916D505C3B5")]
    [InlineData("000D6F00114F7A3B|83FED3407A939723A5C639B26916D505C3B5")]
    [InlineData("|000D6F00114F7A3B|83FED3407A939723A5C639B26916D505C3B5|")]
    [InlineData("G$M:12345$A:000D6F00114F7A3B$I:83FED3407A939723A5C639B26916D505C3B5")]
    [InlineData("HUE:Z:83FED3407A939723A5C639B26916D505C3B5 M:000D6F00114F7A3B D:L3B")]
    public void The_codes_on_labels_are_read(string text)
    {
        var (device, key) = InstallCode.Read(text).ValueOrThrow();
        Assert.Equal("0x000d6f00114f7a3b", device.ToString());
        Assert.Equal(Hex("66B6900981E1EE3CA4206B6B861C02BB"), key);
    }

    [Fact]
    public void Checksums_are_those_of_the_catalogue()
    {
        // https://reveng.sourceforge.io/crc-catalogue/16.htm: the check of "123456789".
        Assert.Equal(0x906E, ZigbeeCrypto.Crc16X25("123456789"u8));
        Assert.Equal(0x29B1, ZigbeeCrypto.Crc16CcittFalse("123456789"u8));
    }

    // Frames from the tests of zigbee-herdsman, test/zcl.test.ts.
    [Fact]
    public void A_report_with_a_text_is_read()
    {
        var frame = ZclFrame.Read(Hex("18 4A 0A 05 00 42 12 6C 75 6D 69 2E 73 65 6E 73 6F 72 5F 77 6C 65 61 6B 2E 61 71 31"))!;
        Assert.True(frame.Header is { IsGeneral: true, FromServer: true, NoDefaultResponse: true, Sequence: 74, Command: 10 });
        var a = ZclPayloads.ReadAttributes(frame.Payload, ZclGeneral.ReportAttributes, ZclClusters.GenBasic, null, out _);
        Assert.Equal((ushort)5, Assert.Single(a).Id);
        Assert.StartsWith("lumi.sensor_wleak", (string)a[0].Value!);
    }

    [Fact]
    public void A_Xiaomi_structure_is_read()
    {
        // 0xFF01: battery 3.005 V in 1, temperature in 3, and more; it says that it is a text, and is cut off at the end.
        var xiaomi = new CL.DeviceProtocols.Catalog.Xiaomi.XiaomiManufacturer();
        var a = Assert.Single(ZclPayloads.ReadAttributes(Hex("01 FF 42 0F 01 21 BD 0B 03 28 1C 04 21 A8 13 05 21 08 00"), ZclGeneral.ReportAttributes, ZclClusters.GenBasic, 0x115F, out _, (id, type, r) => (xiaomi.ReadAttribute(0, id, type, r, out var v), v)));
        Assert.Equal([(0xE001, 3005L), (0xE003, 28L), (0xE004, 5032L), (0xE005, 8L)], xiaomi.Unpack(1, 0, a).Select(v => ((int)v.Key.Id, (long)v.Value!)));
    }

    [Theory]
    [InlineData(ZclType.UInt8, 254L, "FE")]
    [InlineData(ZclType.UInt8, null, "FF")]
    [InlineData(ZclType.Int16, -2150L, "9AF7")]
    [InlineData(ZclType.Int16, null, "0080")]
    [InlineData(ZclType.UInt24, 0x123456L, "563412")]
    [InlineData(ZclType.UInt48, 0x010203040506L, "060504030201")]
    [InlineData(ZclType.Boolean, true, "01")]
    [InlineData(ZclType.Single, 21.5, "0000AC41")]
    [InlineData(ZclType.String, "Hi", "024869")]
    [InlineData(ZclType.String, null, "FF")]
    [InlineData(ZclType.Enum16, 0x0015L, "1500")]
    public void Values_go_there_and_back(ZclType type, object? value, string hex)
    {
        var w = new ZigbeeWriter();
        ZclCodec.Write(w, type, value);
        Assert.Equal(hex, Convert.ToHexString(w.ToArray()));
        Assert.Equal(value, ZclCodec.Read(new ZigbeeReader(Hex(hex)), type));
    }

    [Fact]
    public void Wrong_values_are_refused()
    {
        Assert.Throws<ArgumentException>(() => ZclCodec.Write(new(), ZclType.UInt8, 256));
        Assert.Throws<ArgumentException>(() => ZclCodec.Write(new(), ZclType.Int8, -129));
        Assert.Throws<ArgumentException>(() => ZclCodec.Write(new(), ZclType.UInt8, "many"));
        Assert.Throws<ZigbeeFormatException>(() => ZclCodec.Read(new(Hex("0A 41")), ZclType.String));
        // A count of 65,534 without any bytes behind it.
        Assert.Throws<ZigbeeFormatException>(() => ZclCodec.Read(new(Hex("00 FE FF")), ZclType.Array));
    }

    [Fact]
    public void Every_cluster_has_its_commands_once()
    {
        // In the table of zigbee-herdsman these three have two commands with the same number. Nobody uses them.
        Assert.All(ZclClusters.All.Where(c => c.Id is not (0x001B or 0x0021 or 0x0904)), c =>
        {
            Assert.Equal(c.Commands.Count, c.Commands.Select(x => x.Id).Distinct().Count());
            Assert.Equal(c.Responses.Count, c.Responses.Select(x => x.Id).Distinct().Count());
        });
        Assert.True(ZclClusters.All.Count > 120);
    }

    [Fact]
    public void Optional_parameters_can_be_left_out()
    {
        var c = ZclClusters.GenLevelCtrl.Command("moveToLevelWithOnOff");
        Assert.Equal("FE0A00", Convert.ToHexString(ZclCodec.WriteCommand(c, new Dictionary<string, object?> { ["level"] = 254, ["transtime"] = 10 })));
        Assert.Equal(2, ZclCodec.ReadCommand(c, Hex("FE 0A 00")).Count);
        Assert.Equal(4, ZclCodec.ReadCommand(c, Hex("FE 0A 00 01 01")).Count);
    }

    [Fact]
    public void Tables_of_devices_are_read()
    {
        // One neighbour of three: a router, always on, that is a child and is heard with 200.
        var (total, entries) = ZdoMessages.ReadNeighbors(Hex("00 03 00 01 1122334455667788 0100000000158D00 3412 15 02 01 C8"));
        Assert.Equal(3, total);
        Assert.Equal(new NeighborEntry(new(0x008D150000000001), 0x1234, NodeKind.Router, 1, 1, 200), entries[0]);
    }

    [Fact]
    public void A_backup_goes_there_and_back_in_the_open_format()
    {
        var b = new CoordinatorBackup
        {
            Coordinator = new(0x00124B0018E2B2C1), PanId = 0x1A62, ExtendedPanId = new(0xDDDDDDDDDDDDDDDD), Channel = 11, NetworkKey = Hex("01030507090B0D0F00020406080A0C0D"), KeySequence = 1, FrameCounter = 99, UpdateId = 2,
            ZStackLinkKeySeed = Hex("928A2C479E72A9A53703E8C5F8C3B9A1"),
            Devices = [new BackupDevice(new(0x00158D0001020304)) { NetworkAddress = 0x0C2D, IsChild = true, LinkKey = Hex("00112233445566778899AABBCCDDEEFF"), SendCounter = 5, ReceiveCounter = 6 }, new BackupDevice(new(1))],
        };
        var text = b.ToJson("test", DateTimeOffset.UnixEpoch).ToJsonString();
        var read = CoordinatorBackup.Read(text).ValueOrThrow();
        Assert.True(b.IsSameNetwork(read));
        Assert.Equal(text, read.ToJson("test", DateTimeOffset.UnixEpoch).ToJsonString());
        Assert.DoesNotContain("0103", b.ToString());
        Assert.Equal(DeviceProtocolsErrors.FileInvalid, CoordinatorBackup.Read("{}").Error!.Code);
        Assert.Equal(DeviceProtocolsErrors.FileInvalid, CoordinatorBackup.Read("nothing").Error!.Code);
    }

    [Theory]
    [InlineData("ff0000", 0.640, 0.330)]
    [InlineData("00ff00", 0.300, 0.600)]
    [InlineData("0000ff", 0.150, 0.060)]
    [InlineData("ffffff", 0.313, 0.329)]
    public void Colours_are_their_points(string color, double x, double y)
    {
        var p = ColorMath.ToXy(ColorMath.Parse(color)!.Value);
        Assert.Equal((x, y), (Math.Round(p.X, 3), Math.Round(p.Y, 3)));
        Assert.Equal(color, ColorMath.FromXy(p.X, p.Y));
        var (h, s) = ColorMath.ToHs(ColorMath.Parse(color)!.Value);
        Assert.Equal(color, ColorMath.FromHs(h, s));
    }

    [Fact]
    public void A_battery_loses_its_voltage_slowly_and_then_fast()
    {
        Assert.Equal((0, 6, 42, 100), (BatteryCurve.ButtonCell.LevelAt(2000), BatteryCurve.ButtonCell.LevelAt(2440), BatteryCurve.ButtonCell.LevelAt(2900), BatteryCurve.ButtonCell.LevelAt(3100)));
        Assert.Equal(50, new BatteryCurve(2000, 3000).LevelAt(2500));
    }

    [Fact]
    public void What_is_known_about_devices_goes_there_and_back()
    {
        var n = new ZigbeeNode(new(0x00158D0001020304), 0x1234)
        {
            Kind = NodeKind.EndDevice, ManufacturerCode = 0x115F, ListensAlways = false, IsReady = true, ConfiguredFor = "x:1", Product = new() { Manufacturer = "LUMI", Model = "lumi.x", PowerSource = 3 },
            Endpoints = [new(1) { ProfileId = 260, DeviceId = 7, Inputs = [0, 1], Outputs = [6] }],
        };
        n.Store(new(1, 6, 0), new(true, DateTimeOffset.UnixEpoch));
        n.Store(new(1, 0x402, 0), new(-120L, DateTimeOffset.UnixEpoch));
        n.Store(new(1, 0x40D, 0), new(0.0004, DateTimeOffset.UnixEpoch));
        n.Store(new(1, 0, 5), new("lumi.x", DateTimeOffset.UnixEpoch));
        var text = ZigbeeCache.Write(new(1), new(new(5)), [n]);
        var (coordinator, nodes) = ZigbeeCache.Read(text, new(new(5))).ValueOrThrow();
        Assert.Equal(new IeeeAddress(1), coordinator);
        Assert.Equal(n.Product, nodes[0].Product);
        Assert.Equal(n.Values.OrderBy(v => v.Key.Cluster).Select(v => v.Value), nodes[0].Values.OrderBy(v => v.Key.Cluster).Select(v => v.Value));
        Assert.Equal(text, ZigbeeCache.Write(new(1), new(new(5)), nodes));
        Assert.True(ZigbeeCache.Read(text, new(new(6))).IsFailure);
    }
}
