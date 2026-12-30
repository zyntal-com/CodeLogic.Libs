using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Cc;

// Mirrors zwave-js packages/zwave-js/src/lib/test/cc/ManufacturerProprietary.test.ts (manufacturer 0x1234, data c0ffee).
public class ManufacturerProprietaryCcTests
{
    [Fact]
    public void Serializes_manufacturer_id_and_data()
    {
        var cc = new ManufacturerProprietaryCommand(0x1234, new byte[] { 0xC0, 0xFF, 0xEE });
        Assert.Equal(0x12, cc.Command);
        Assert.Equal("911234C0FFEE", CcTest.Hex(cc));
        Assert.Equal("911234", CcTest.Hex(new ManufacturerProprietaryCommand(0x1234)));
    }

    [Fact]
    public void Parses_under_command_zero()
    {
        var cc = CcTest.Parse<ManufacturerProprietaryCommand>("911234C0FFEE");
        Assert.Equal(0x1234, cc.ManufacturerId);
        Assert.Equal(new byte[] { 0xC0, 0xFF, 0xEE }, cc.Data.ToArray());
        Assert.Empty(cc.GetValues());
        Assert.Empty(CcTest.Parse<ManufacturerProprietaryCommand>("911234").Data.ToArray());
        Assert.NotNull(CcTest.Parse<UnknownCommand>("9112").Reason);
    }

    [Fact]
    public void Expects_a_response_with_the_same_manufacturer_only_when_asked()
    {
        var plain = new ManufacturerProprietaryCommand(0x1234, new byte[] { 1 });
        Assert.False(plain.ExpectsReport);
        Assert.False(plain.IsExpectedReport(CcTest.Parse<ManufacturerProprietaryCommand>("911234C0")));

        var request = new ManufacturerProprietaryCommand(0x1234, new byte[] { 1 }, expectsResponse: true);
        Assert.True(request.ExpectsReport);
        Assert.True(request.IsExpectedReport(CcTest.Parse<ManufacturerProprietaryCommand>("911234C0FFEE")));
        Assert.False(request.IsExpectedReport(CcTest.Parse<ManufacturerProprietaryCommand>("914321C0")));
    }

    [Fact]
    public void Definition_is_generic()
    {
        var def = CcRegistry.Get(CommandClasses.ManufacturerProprietary)!;
        Assert.Equal(1, def.ImplementedVersion);
        Assert.Equal([0], def.Commands.Keys);
        Assert.Null(def.Interviewer);
        Assert.Null(def.SetValue);
        Assert.Null(def.PollValue);
    }
}
