using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Cc;

// Spec-derived vectors (zwave-js has no byte-level tests for this CC).
public class NodeNamingAndLocationCcTests
{
    [Fact]
    public void Name_set_uses_ascii_when_possible()
    {
        Assert.Equal("7701004B69746368656E", CcTest.Hex(new NodeNamingAndLocationNameSet("Kitchen")));
        Assert.Equal("770102004B00FC006300680065", CcTest.Hex(new NodeNamingAndLocationNameSet("Küche")));
        Assert.Equal("Kitchen", CcTest.Parse<NodeNamingAndLocationNameSet>("7701004B69746368656E").Name);
    }

    [Fact]
    public void Text_is_cut_to_16_bytes()
    {
        Assert.Equal("770100" + Convert.ToHexString("ABCDEFGHIJKLMNOP"u8), CcTest.Hex(new NodeNamingAndLocationNameSet("ABCDEFGHIJKLMNOPQRST")));
        // UTF-16: 8 characters
        Assert.Equal(2 + 1 + 16, CcTest.Hex(new NodeNamingAndLocationLocationSet("ÄÄÄÄÄÄÄÄÄÄ")).Length / 2);
    }

    [Fact]
    public void Name_report_decodes_and_strips()
    {
        var report = CcTest.Parse<NodeNamingAndLocationNameReport>("770302004B00FC006300680065");
        Assert.Equal("Küche", report.Name);
        // NUL padding and control characters
        Assert.Equal("AB", CcTest.Parse<NodeNamingAndLocationNameReport>("770300410142000000").Name);
        Assert.True(new NodeNamingAndLocationNameGet().IsExpectedReport(report));
        var value = Assert.Single(report.GetValues());
        Assert.Equal(new ValueId(CommandClasses.NodeNamingAndLocation, 0, "name"), value.Id);
        Assert.Equal("Node name", value.Metadata!.Label);
    }

    [Fact]
    public void Values_are_on_the_root_device()
    {
        var report = CcTest.Parse<NodeNamingAndLocationLocationReport>("770600" + Convert.ToHexString("Garage"u8));
        report.EndpointIndex = 3;
        Assert.Equal(NodeNamingAndLocationCc.Location(), Assert.Single(report.GetValues()).Id);
        Assert.Equal("Garage", report.Location);
    }

    [Theory]
    [InlineData("770302004B00")] // odd UTF-16 length
    [InlineData("770300" + "4142434445464748494A4B4C4D4E4F5051")] // 17 bytes
    [InlineData("7703")] // no encoding byte
    public void Invalid_reports_are_unknown(string hex) => Assert.NotNull(CcTest.Parse<UnknownCommand>(hex).Reason);

    [Fact]
    public void Gets_serialize()
    {
        Assert.Equal("7702", CcTest.Hex(new NodeNamingAndLocationNameGet()));
        Assert.Equal("7705", CcTest.Hex(new NodeNamingAndLocationLocationGet()));
        Assert.Equal("770400" + Convert.ToHexString("Hall"u8), CcTest.Hex(new NodeNamingAndLocationLocationSet("Hall")));
        Assert.Equal("Hall", CcTest.Parse<NodeNamingAndLocationLocationSet>("770400" + Convert.ToHexString("Hall"u8)).Location);
    }

    [Fact]
    public void Set_value_and_poll_hooks()
    {
        var def = CcRegistry.Get(CommandClasses.NodeNamingAndLocation)!;
        Assert.Equal("A", Assert.IsType<NodeNamingAndLocationNameSet>(def.SetValue!(NodeNamingAndLocationCc.Name(), "A", ValueSetOptions.None)).Name);
        Assert.Equal("B", Assert.IsType<NodeNamingAndLocationLocationSet>(def.SetValue(NodeNamingAndLocationCc.Location(), "B", ValueSetOptions.None)).Location);
        Assert.Throws<ArgumentException>(() => def.SetValue(NodeNamingAndLocationCc.Name(), 1, ValueSetOptions.None));
        Assert.IsType<NodeNamingAndLocationNameGet>(def.PollValue!(NodeNamingAndLocationCc.Name()));
        Assert.IsType<NodeNamingAndLocationLocationGet>(def.PollValue(NodeNamingAndLocationCc.Location()));
    }

    [Fact]
    public async Task Interview_queries_name_and_location_on_the_root_only()
    {
        var def = CcRegistry.Get(CommandClasses.NodeNamingAndLocation)!;
        var ctx = new Group2InterviewFake(CommandClasses.NodeNamingAndLocation, 1, get => get switch
        {
            NodeNamingAndLocationNameGet => new NodeNamingAndLocationNameReport("Lamp"),
            _ => null, // location times out
        });
        Assert.True((await def.Interviewer!.InterviewAsync(ctx, default)).IsSuccess);
        Assert.Equal(2, ctx.Sent.Count);
        Assert.Equal("Lamp", ctx.Values[NodeNamingAndLocationCc.Name()]);

        var endpoint = new Group2InterviewFake(CommandClasses.NodeNamingAndLocation, 1) { EndpointIndex = 1 };
        Assert.True((await def.Interviewer.InterviewAsync(endpoint, default)).IsSuccess);
        Assert.Empty(endpoint.Sent);
    }
}
