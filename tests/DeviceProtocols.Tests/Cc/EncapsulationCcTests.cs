using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Encapsulation;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Cc;

public class EncapsulationCcTests
{
    [Fact]
    public void Supervision_get_wraps_the_command_and_round_trips()
    {
        var get = new SupervisionGet(5, new BinarySwitchSet(true));
        Assert.Equal("6C0185042501FFFF", CcTest.Hex(get));

        var parsed = CcTest.Parse<SupervisionGet>("6C0185042501FFFF");
        Assert.Equal(5, parsed.SessionId);
        Assert.True(parsed.RequestStatusUpdates);
        var inner = Assert.IsType<BinarySwitchSet>(parsed.Encapsulated);
        Assert.True(inner.TargetValue);
        Assert.True(inner.Encapsulation.HasFlag(EncapsulationFlags.Supervision));
    }

    [Fact]
    public void Supervision_report_matches_its_session()
    {
        var working = CcTest.Parse<SupervisionReport>("6C02850105");
        Assert.True(working.MoreUpdatesFollow);
        Assert.Equal(SupervisionStatus.Working, working.Status);
        Assert.Equal(TimeSpan.FromSeconds(5), working.RemainingDuration!.Value.Value);

        var done = CcTest.Parse<SupervisionReport>("6C0205FF00");
        Assert.Equal(SupervisionStatus.Success, done.Status);
        Assert.Null(done.RemainingDuration);

        Assert.True(new SupervisionGet(5, new BinarySwitchSet(true)).IsExpectedReport(done));
        Assert.False(new SupervisionGet(6, new BinarySwitchSet(true)).IsExpectedReport(done));
        Assert.Equal("6C0205FF00", CcTest.Hex(new SupervisionReport(5, SupervisionStatus.Success)));
    }

    [Fact]
    public void Multi_channel_encapsulation_sets_the_inner_endpoint()
    {
        var parsed = CcTest.Parse<MultiChannelEncapsulation>("600D0300250300");
        var inner = Assert.IsType<BinarySwitchReport>(parsed.Encapsulated);
        Assert.Equal(3, inner.EndpointIndex);
        Assert.False(inner.CurrentValue);

        Assert.Equal("600D0002250300", CcTest.Hex(new MultiChannelEncapsulation(new BinarySwitchReport(false), 2)));
        // Bit mask destination: endpoints 1 and 3.
        Assert.Equal("600D00852502", CcTest.Hex(new MultiChannelEncapsulation(new BinarySwitchGet(), 0, [1, 3])));
    }

    [Fact]
    public void Multi_channel_encapsulation_forwards_report_matching()
    {
        var encap = new MultiChannelEncapsulation(new BinarySwitchGet(), 2);
        Assert.True(encap.ExpectsReport);
        Assert.True(encap.IsExpectedReport(CcTest.Parse<MultiChannelEncapsulation>("600D0200250300")));
    }

    [Fact]
    public void Multi_channel_v1_encapsulation()
    {
        var parsed = CcTest.Parse<MultiChannelEncapsulationV1>("600602250300");
        Assert.Equal(2, parsed.Instance);
        Assert.Equal(2, parsed.Encapsulated!.EndpointIndex);
    }

    [Fact]
    public void End_point_report_with_and_without_aggregated_count()
    {
        var r = CcTest.Parse<MultiChannelEndPointReport>("6008C00301");
        Assert.True(r.IsDynamic);
        Assert.True(r.IdenticalCapabilities);
        Assert.Equal(3, r.IndividualCount);
        Assert.Equal((byte?)1, r.AggregatedCount);

        var v3 = CcTest.Parse<MultiChannelEndPointReport>("60080002");
        Assert.Null(v3.AggregatedCount);
        Assert.Equal(2, v3.IndividualCount);
    }

    [Fact]
    public void Capability_report_and_values()
    {
        var r = CcTest.Parse<MultiChannelCapabilityReport>("600A0210012532");
        Assert.Equal(2, r.ReportedEndpoint);
        Assert.Equal(0x10, r.DeviceClass.Generic);
        Assert.Equal(0x01, r.DeviceClass.Specific);
        Assert.Equal([CommandClasses.BinarySwitch, CommandClasses.Meter], r.CommandClasses.Supported);
        var values = CcTest.Values(r);
        Assert.Equal(new[] { CommandClasses.BinarySwitch, CommandClasses.Meter }, (CommandClasses[])values[MultiChannelCc.EndpointCcs(2)]!);
        Assert.True(new MultiChannelCapabilityGet(2).IsExpectedReport(r));
        Assert.False(new MultiChannelCapabilityGet(3).IsExpectedReport(r));
        Assert.Equal("600902", CcTest.Hex(new MultiChannelCapabilityGet(2)));
    }

    [Fact]
    public void Removed_dynamic_endpoint_clears_values()
    {
        var r = CcTest.Parse<MultiChannelCapabilityReport>("600A82FF00");
        Assert.True(r.WasRemoved);
        Assert.All(r.GetValues(), v => Assert.Null(v.Value));
    }

    [Fact]
    public void End_point_find_and_aggregated_members()
    {
        Assert.Equal("600BFFFF", CcTest.Hex(new MultiChannelEndPointFind(0xFF, 0xFF)));
        var found = CcTest.Parse<MultiChannelEndPointFindReport>("600C00FFFF010203");
        Assert.Equal([1, 2, 3], found.FoundEndpoints);

        var members = CcTest.Parse<MultiChannelAggregatedMembersReport>("600F04010B");
        Assert.Equal(4, members.AggregatedEndpoint);
        Assert.Equal([1, 2, 4], members.Members);
    }

    [Fact]
    public void V1_get_report()
    {
        Assert.Equal("600425", CcTest.Hex(new MultiChannelGetV1(CommandClasses.BinarySwitch)));
        var r = CcTest.Parse<MultiChannelReportV1>("60052503");
        Assert.Equal(3, r.EndpointCount);
        Assert.True(new MultiChannelGetV1(CommandClasses.BinarySwitch).IsExpectedReport(r));
    }

    [Fact]
    public void Unnecessary_endpoints()
    {
        (byte, byte)? Classes(byte ep) => ep switch { 1 => ((byte)0x10, (byte)1), 2 => ((byte)0x21, (byte)1), _ => ((byte)0x31, (byte)1) };
        Assert.True(MultiChannelCc.AreEndpointsUnnecessary([1, 2, 3], Classes));
        Assert.False(MultiChannelCc.AreEndpointsUnnecessary([1, 2], _ => ((byte)0x10, (byte)1)));
        Assert.False(MultiChannelCc.AreEndpointsUnnecessary([1, 2], ep => ep == 1 ? ((byte)0x10, (byte)1) : ((byte)0x11, (byte)1)));
    }

    [Fact]
    public void Crc16_encapsulation_round_trips_and_rejects_bad_checksum()
    {
        var hex = CcTest.Hex(new Crc16Encapsulation(new BinarySwitchGet()));
        Assert.StartsWith("56012502", hex);
        var parsed = CcTest.Parse<Crc16Encapsulation>(hex);
        Assert.IsType<BinarySwitchGet>(parsed.Encapsulated);
        Assert.True(parsed.Encapsulated!.Encapsulation.HasFlag(EncapsulationFlags.Crc16));

        var bad = hex[..^2] + (hex[^2..] == "00" ? "01" : "00");
        Assert.IsType<UnknownCommand>(CcRegistry.Parse(Convert.FromHexString(bad), 2, CcTest.Context()));
    }

    [Fact]
    public void Crc16_matches_the_zwave_js_vector()
    {
        // zwave-js CRC16CC.test.ts: Basic Get, CRC over 56 01 20 02.
        Assert.Equal("560120024D26", CcTest.Hex(new Crc16Encapsulation(new CL.DeviceProtocols.Protocols.ZWave.Cc.Management.BasicGet())));
    }

    [Fact]
    public void Multi_command_round_trip()
    {
        var multi = new MultiCommandEncapsulation([new BinarySwitchGet(), new BinarySwitchSet(false)]);
        Assert.Equal("8F0102022502042501" + "00FF", CcTest.Hex(multi));
        var parsed = CcTest.Parse<MultiCommandEncapsulation>(CcTest.Hex(multi));
        Assert.Equal(2, parsed.EncapsulatedCommands.Count);
        Assert.IsType<BinarySwitchSet>(parsed.EncapsulatedCommands[1]);
    }

    [Fact]
    public void Transport_service_segments_round_trip()
    {
        var datagram = Enumerable.Range(0, 100).Select(i => (byte)i).ToArray();
        var segments = TransportServiceCc.Segment(datagram, 3);
        Assert.Equal(3, segments.Count);

        var buffer = new byte[100];
        foreach (var segment in segments)
        {
            var hex = CcTest.Hex(segment);
            switch (CcRegistry.Parse(Convert.FromHexString(hex), 2, CcTest.Context()))
            {
                case TransportServiceFirstSegment first:
                    Assert.Equal(100, first.DatagramSize);
                    Assert.Equal(3, first.SessionId);
                    first.PartialDatagram.CopyTo(buffer, 0);
                    break;
                case TransportServiceSubsequentSegment next:
                    Assert.Equal(3, next.SessionId);
                    next.PartialDatagram.CopyTo(buffer, next.DatagramOffset);
                    break;
                case var other:
                    Assert.Fail($"Unexpected {other.GetType().Name}");
                    break;
            }
        }
        Assert.Equal(datagram, buffer);
    }

    [Fact]
    public void Transport_service_large_datagram_uses_the_command_bits()
    {
        var datagram = new byte[300];
        var first = (TransportServiceFirstSegment)TransportServiceCc.Segment(datagram, 1)[0];
        Assert.Equal(0xC1, first.Command);
        var parsed = CcTest.Parse<TransportServiceFirstSegment>(CcTest.Hex(first));
        Assert.Equal(300, parsed.DatagramSize);
    }

    [Fact]
    public void Transport_service_control_commands()
    {
        Assert.Equal("55C83001", CcTest.Hex(new TransportServiceSegmentRequest(3, 1)));
        Assert.Equal(1, CcTest.Parse<TransportServiceSegmentRequest>("55C83001").DatagramOffset);
        Assert.Equal("55E830", CcTest.Hex(new TransportServiceSegmentComplete(3)));
        Assert.Equal(3, CcTest.Parse<TransportServiceSegmentComplete>("55E830").SessionId);
        Assert.Equal(2, CcTest.Parse<TransportServiceSegmentWait>("55F002").PendingSegments);
    }
}
