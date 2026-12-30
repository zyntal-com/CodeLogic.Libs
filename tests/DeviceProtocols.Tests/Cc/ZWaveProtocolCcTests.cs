using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Cc;

// zwave-js has no tests for these CCs; the vectors follow its parsers and serializers. The definitions are used directly,
// so the tests do not depend on them being registered.
public class ZWaveProtocolCcTests
{
    private static CommandClass Parse(string hex)
    {
        var frame = CcFrame.Parse(Convert.FromHexString(hex), 2);
        var def = frame.CommandClass == CommandClasses.ZWaveProtocol ? ZWaveProtocolCc.Definition : ZWaveLongRangeCc.Definition;
        Assert.Equal(def.CommandClass, frame.CommandClass);
        return def.Commands[frame.Command](frame, CcTest.Context());
    }

    private static T Parse<T>(string hex) where T : CommandClass => Assert.IsType<T>(Parse(hex));

    // Mask of 29 bytes with nodes 1, 3 and 9.
    private static readonly string Mask = "0501" + new string('0', 54);

    // Listening, routing, 40k + 9.6k, version 3; end node with specific class, beaming; 100k; basic 4, generic 0x10,
    // specific 1; supports 0x25 and 0xF101, controls 0x20.
    private const string Nif = "DB1C0104100125F101EF20";

    [Theory]
    [InlineData("0101" + Nif)]
    [InlineData("0102")]
    [InlineData("010305C0FFEE01")]
    [InlineData("0105")]
    [InlineData("010742")]
    [InlineData("010805")]
    [InlineData("01090703DB1C01041001")]
    [InlineData("010B02")]
    [InlineData("010C051203041200")]
    [InlineData("010D07" + Nif)]
    [InlineData("010F02")]
    [InlineData("0110")]
    [InlineData("01110101")]
    [InlineData("01120101")]
    [InlineData("01130100")]
    [InlineData("0114011008")]
    [InlineData("01150506000000")]
    [InlineData("011609")]
    [InlineData("011704")]
    [InlineData("011705")]
    [InlineData("0118000E")]
    [InlineData("011903")]
    [InlineData("011A020A0B")]
    [InlineData("011F00020102")]
    [InlineData("01200001")]
    [InlineData("0122010A")]
    [InlineData("01220000")]
    [InlineData("0123" + Nif)]
    [InlineData("01240501")]
    [InlineData("01250102")]
    [InlineData("0126DEADBEEF")]
    [InlineData("0127" + Nif)]
    [InlineData("0128" + Nif)]
    [InlineData("0407AABB")]
    [InlineData("0401")]
    public void Commands_survive_a_round_trip(string hex)
    {
        // The return route vector has a trailing byte that is not part of the command.
        var expected = hex == "010C051203041200" ? "010C0512030412" : hex;
        Assert.Equal(expected, CcTest.Hex(Parse(hex)));
    }

    [Fact]
    public void Every_command_has_its_own_command_byte()
    {
        Assert.Equal(35, ZWaveProtocolCc.Definition.Commands.Count);
        Assert.Equal(1, ZWaveProtocolCc.Definition.ImplementedVersion);
        Assert.Equal(1, ZWaveLongRangeCc.Definition.ImplementedVersion);
    }

    [Fact]
    public void Node_information_frame()
    {
        var info = Parse<ZWaveProtocolNodeInformationFrame>("0101" + Nif).Info;
        Assert.True(info.Protocol.IsListening);
        Assert.Equal(DataRates.Rate9600 | DataRates.Rate40k | DataRates.Rate100k, info.Protocol.SupportedDataRates);
        Assert.Equal(new DeviceClass(4, 0x10, 1), info.DeviceClass);
        Assert.Equal([CommandClasses.BinarySwitch, (CommandClasses)0xF101], info.CommandClasses.Supported);
        Assert.Equal([CommandClasses.Basic], info.CommandClasses.Controlled);
        Assert.True(new ZWaveProtocolRequestNodeInformationFrame().IsExpectedReport(Parse("0101" + Nif)));
        // Without a specific class it is written with specific class 0.
        Assert.Equal("0101DB1C0104100025", CcTest.Hex(Parse("0101DB1801041025")));
    }

    [Fact]
    public void Find_nodes_in_range()
    {
        var full = Parse<ZWaveProtocolFindNodesInRange>("01049D" + Mask + "0203");
        Assert.Equal([1, 3, 9], full.CandidateNodeIds);
        Assert.Equal(ProtocolWakeUpTime.Beam250Ms, full.WakeUpTime);
        Assert.Equal(ZWaveDataRate.Rate100k, full.DataRate);
        Assert.Equal("01049D" + Mask + "0203", CcTest.Hex(full));

        // Speed only.
        var speed = Parse<ZWaveProtocolFindNodesInRange>("0104810502");
        Assert.Equal((ProtocolWakeUpTime.None, ZWaveDataRate.Rate40k), (speed.WakeUpTime, speed.DataRate));
        // No speed: 9.6 kbit/s, wake-up time optional and unknown ones ignored.
        var wake = Parse<ZWaveProtocolFindNodesInRange>("0104010501");
        Assert.Equal((ProtocolWakeUpTime.Beam1000Ms, ZWaveDataRate.Rate9k6), (wake.WakeUpTime, wake.DataRate));
        Assert.Equal(ProtocolWakeUpTime.None, Parse<ZWaveProtocolFindNodesInRange>("0104010507").WakeUpTime);
        Assert.Equal(ProtocolWakeUpTime.None, Parse<ZWaveProtocolFindNodesInRange>("01040105").WakeUpTime);
        Assert.Throws<ArgumentException>(() => Parse("01048105"));
        Assert.Throws<ArgumentException>(() => Parse("010481050102" + "03"));
        Assert.Throws<PayloadTooShortException>(() => Parse("010403" + "05"));
    }

    [Fact]
    public void Range_commands()
    {
        var info = Parse<ZWaveProtocolRangeInfo>("01061D" + Mask);
        Assert.Equal([1, 3, 9], info.NeighborNodeIds);
        Assert.Null(info.WakeUpTime);
        Assert.Equal("01061D" + Mask, CcTest.Hex(info));
        Assert.Equal(ProtocolWakeUpTime.Beam1000Ms, Parse<ZWaveProtocolRangeInfo>("0106010501").WakeUpTime);
        Assert.True(new ZWaveProtocolGetNodesInRange().IsExpectedReport(info));

        var transfer = Parse<ZWaveProtocolTransferRangeInformation>("010A07021D" + Mask);
        Assert.Equal((7, 2), (transfer.SequenceNumber, transfer.TestedNodeId));
        Assert.Equal([1, 3, 9], transfer.NeighborNodeIds);
        Assert.Equal("010A07021D" + Mask, CcTest.Hex(transfer));

        var registered = Parse<ZWaveProtocolNewRangeRegistered>("010E021D" + Mask);
        Assert.Equal([1, 3, 9], registered.NeighborNodeIds);
        Assert.Equal("010E021D" + Mask, CcTest.Hex(registered));
    }

    [Fact]
    public void Return_routes()
    {
        // To node 5, route 1, repeaters 3 and 4, 40 kbit/s, 1000 ms beam.
        var route = Parse<ZWaveProtocolAssignReturnRoute>("010C0512030412");
        Assert.Equal((5, 1), (route.DestinationNodeId, route.RouteIndex));
        Assert.Equal([3, 4], route.Repeaters);
        Assert.Equal((ZWaveDataRate.Rate40k, ProtocolWakeUpTime.Beam1000Ms), (route.DestinationSpeed, route.DestinationWakeUp));
        Assert.Equal(ZWaveDataRate.Rate100k, Parse<ZWaveProtocolAssignSucReturnRoute>("01140104" + "02030405" + "20").DestinationSpeed);
        Assert.Throws<ArgumentException>(() => Parse("010C0505010203040508"));
        Assert.Throws<PayloadTooShortException>(() => Parse("010C051203"));
    }

    [Fact]
    public void Presentation_suc_and_lost()
    {
        var include = Parse<ZWaveProtocolTransferPresentation>("010805");
        Assert.True(include.SupportsNwi && include.IncludeNode && !include.ExcludeNode);
        Assert.True(Parse<ZWaveProtocolTransferPresentation>("010802").ExcludeNode);
        Assert.Throws<ArgumentException>(() => Parse("010806"));

        Assert.False(Parse<ZWaveProtocolSucNodeId>("011101").IsSis); // capabilities are optional here
        Assert.True(Parse<ZWaveProtocolSetSuc>("01120001").EnableSis);
        Assert.Throws<PayloadTooShortException>(() => Parse("011201"));
        Assert.True(Parse<ZWaveProtocolAcceptLost>("011705").Accepted);
        Assert.Throws<ArgumentException>(() => Parse("011701"));
        Assert.Null(Parse<ZWaveProtocolSetNwiMode>("01220100").TimeoutMinutes);
    }

    [Fact]
    public void Node_lists_and_power()
    {
        Assert.Equal([5, 6], Parse<ZWaveProtocolStaticRouteRequest>("011505E9060000").RequestedNodeIds);
        Assert.Throws<ArgumentException>(() => new ZWaveProtocolStaticRouteRequest([233]));

        Assert.Equal(2, Parse<ZWaveProtocolNopPower>("0118A7").PowerDampening);
        Assert.Equal(0, Parse<ZWaveProtocolNopPower>("011801").PowerDampening);
        Assert.Throws<ArgumentException>(() => Parse("0118000F"));
        Assert.Throws<PayloadTooShortException>(() => Parse("0118"));

        var exist = Parse<ZWaveProtocolNodesExist>("011F00020102");
        Assert.True(exist.IsExpectedReport(Parse("01200001")));
        Assert.False(exist.IsExpectedReport(Parse("01200101")));
        Assert.True(new ZWaveProtocolReserveNodeIds(2).IsExpectedReport(Parse("011A020A0B")));
        Assert.Throws<PayloadTooShortException>(() => Parse("011A020A"));
    }
}
