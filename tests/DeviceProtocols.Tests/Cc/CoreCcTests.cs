using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Management;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Cc;

public class CoreCcTests
{
    [Fact]
    public void No_operation_is_just_the_cc_byte()
    {
        Assert.Equal("00", CcTest.Hex(new NoOperation()));
        CcTest.Parse<NoOperation>("00");
    }

    [Fact]
    public void Basic_set_get_report()
    {
        Assert.Equal("200163", CcTest.Hex(new BasicSet(99)));
        Assert.Equal("2002", CcTest.Hex(new BasicGet()));

        var v1 = CcTest.Parse<BasicReport>("200332");
        Assert.Equal(50, v1.CurrentValue);
        Assert.Null(v1.TargetValue);

        var v2 = CcTest.Parse<BasicReport>("2003006305");
        Assert.Equal(0, v2.CurrentValue);
        Assert.Equal(99, v2.TargetValue);
        Assert.Equal(TimeSpan.FromSeconds(5), v2.RemainingDuration!.Value.Value);
        Assert.True(new BasicGet().IsExpectedReport(v2));
    }

    [Fact]
    public void Received_basic_set_is_an_event()
    {
        var set = CcTest.Parse<BasicSet>("2001FF");
        var value = Assert.Single(set.GetValues());
        Assert.Equal("event", value.Id.Property);
        Assert.Equal(255, value.Value);
    }

    [Fact]
    public void Version_report_v1_and_v2()
    {
        var v1 = CcTest.Parse<VersionReport>("86120304140102");
        Assert.Equal("4.20", v1.ProtocolVersion);
        Assert.Equal(["1.2"], v1.FirmwareVersions);
        Assert.Null(v1.HardwareVersion);

        var v2 = CcTest.Parse<VersionReport>("8612030414010203020102" + "0304");
        Assert.Equal((byte?)3, v2.HardwareVersion);
        Assert.Equal(["1.2", "1.2", "3.4"], v2.FirmwareVersions);
    }

    [Fact]
    public void Version_command_class_get_matches_only_its_cc()
    {
        var get = new VersionCommandClassGet(CommandClasses.BinarySwitch);
        Assert.Equal("861325", CcTest.Hex(get));
        var report = CcTest.Parse<VersionCommandClassReport>("86142502");
        Assert.True(get.IsExpectedReport(report));
        Assert.False(new VersionCommandClassGet(CommandClasses.Basic).IsExpectedReport(report));
    }

    [Fact]
    public void Manufacturer_specific_report()
    {
        var r = CcTest.Parse<ManufacturerSpecificReport>("7205011500010002");
        Assert.Equal(0x0115, r.ManufacturerId);
        Assert.Equal(0x0001, r.ProductType);
        Assert.Equal(0x0002, r.ProductId);
        Assert.Equal("7204", CcTest.Hex(new ManufacturerSpecificGet()));
    }

    [Fact]
    public void Device_specific_report_utf8_and_hex()
    {
        // Type 1 (serial number), format 0 (UTF-8), length 3.
        var utf8 = CcTest.Parse<ManufacturerSpecificDeviceSpecificReport>("72070103414243");
        Assert.Equal(DeviceIdType.SerialNumber, utf8.Type);
        Assert.Equal("ABC", utf8.DeviceId);
        // Format 1 (binary), length 2.
        var bin = CcTest.Parse<ManufacturerSpecificDeviceSpecificReport>("7207012201AB");
        Assert.Equal("0x01ab", bin.DeviceId.ToLowerInvariant());
    }

    [Fact]
    public void ZWave_plus_info_report()
    {
        var r = CcTest.Parse<ZWavePlusInfoReport>("5E0202050006000601");
        Assert.Equal(2, r.ZWavePlusVersion);
        Assert.Equal(5, r.RoleType);
        Assert.Equal(0, r.NodeType);
        Assert.Equal(0x0600, r.InstallerIcon);
        Assert.Equal(0x0601, r.UserIcon);
    }

    [Fact]
    public void Application_status_and_simple_notifications()
    {
        var busy = CcTest.Parse<ApplicationBusy>("22010105");
        Assert.Equal(5, busy.WaitTime);
        CcTest.Parse<ApplicationRejectedRequest>("220200");
        CcTest.Parse<DeviceResetLocallyNotification>("5A01");
        CcTest.Parse<Hail>("8201");
    }

    [Fact]
    public void Unknown_command_never_throws()
    {
        Assert.IsType<UnknownCommand>(CcRegistry.Parse(new byte[] { 0x20, 0x7F }, 2, CcTest.Context()));
        Assert.IsType<UnknownCommand>(CcRegistry.Parse(new byte[] { 0x72, 0x05, 0x01 }, 2, CcTest.Context()));
    }
}
