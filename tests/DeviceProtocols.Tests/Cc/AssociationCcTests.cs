using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Encapsulation;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Management;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Cc;

// Byte vectors from zwave-js packages/zwave-js/src/lib/test/cc/AssociationCC.test.ts,
// MultiChannelAssociationCC.test.ts and AssociationGroupInfoCC.test.ts.

public class AssociationCcTests
{
    [Fact]
    public void Supported_groupings_get_and_report()
    {
        Assert.Equal("8505", CcTest.Hex(new AssociationSupportedGroupingsGet()));
        var report = CcTest.Parse<AssociationSupportedGroupingsReport>("850607");
        Assert.Equal(7, report.GroupCount);
        Assert.True(new AssociationSupportedGroupingsGet().IsExpectedReport(report));
        Assert.Equal(7, CcTest.Values(report)[AssociationCc.GroupCount()]);
    }

    [Fact]
    public void Set_get_and_remove_serialize()
    {
        Assert.Equal("850105010205", CcTest.Hex(new AssociationSet(5, [1, 2, 5])));
        Assert.Equal("850209", CcTest.Hex(new AssociationGet(9)));
        Assert.Equal("850405010205", CcTest.Hex(new AssociationRemove(5, [1, 2, 5])));
        Assert.Equal("850405", CcTest.Hex(new AssociationRemove(5)));
        Assert.Equal("850400", CcTest.Hex(new AssociationRemove()));
    }

    [Fact]
    public void Set_and_get_validate_their_arguments()
    {
        Assert.Throws<ArgumentException>(() => new AssociationSet(0, [1]));
        Assert.Throws<ArgumentException>(() => new AssociationSet(1, [233]));
        Assert.Throws<ArgumentException>(() => new AssociationSet(1, [0]));
        Assert.Throws<ArgumentException>(() => new AssociationGet(0));
        // Removing invalid node IDs is allowed (zwave-js GH#3606).
        Assert.Equal("850401E9", CcTest.Hex(new AssociationRemove(1, [233])));
    }

    [Fact]
    public void Received_set_and_remove_parse()
    {
        var set = CcTest.Parse<AssociationSet>("850105010205");
        Assert.Equal(5, set.GroupId);
        Assert.Equal([1, 2, 5], set.NodeIds);

        var all = CcTest.Parse<AssociationRemove>("850400");
        Assert.Null(all.GroupId);
        Assert.Empty(all.NodeIds!);
        var one = CcTest.Parse<AssociationRemove>("85040302");
        Assert.Equal(3, one.GroupId);
        Assert.Equal([2], one.NodeIds!);
    }

    [Fact]
    public void Report_parses_and_stores_values()
    {
        var report = CcTest.Parse<AssociationReport>("85030509000102" + "05");
        Assert.Equal(5, report.GroupId);
        Assert.Equal(9, report.MaxNodes);
        Assert.Equal(0, report.ReportsToFollow);
        Assert.Equal([1, 2, 5], report.NodeIds);

        var values = CcTest.Values(report);
        Assert.Equal(9, values[AssociationCc.MaxNodes(5)]);
        Assert.Equal([1, 2, 5], Assert.IsAssignableFrom<IReadOnlyList<int>>(values[AssociationCc.NodeIds(5)]));

        Assert.True(new AssociationGet(5).IsExpectedReport(report));
        Assert.False(new AssociationGet(4).IsExpectedReport(report));
        Assert.Equal("85030509000102" + "05", CcTest.Hex(report));
    }

    [Fact]
    public void Report_segments_merge()
    {
        var first = CcTest.Parse<AssociationReport>("850301140103");
        var last = CcTest.Parse<AssociationReport>("8503011400040506");
        Assert.Equal(1, first.ReportsToFollow);
        var merged = AssociationReport.Merge([first, last]);
        Assert.Equal([3, 4, 5, 6], merged.NodeIds);
        Assert.Equal(20, merged.MaxNodes);
        Assert.Equal(0, merged.ReportsToFollow);
    }

    [Fact]
    public void Specific_group_get_and_report()
    {
        Assert.Equal("850B", CcTest.Hex(new AssociationSpecificGroupGet()));
        var report = CcTest.Parse<AssociationSpecificGroupReport>("850C03");
        Assert.Equal(3, report.Group);
        Assert.True(new AssociationSpecificGroupGet().IsExpectedReport(report));
    }

    [Fact]
    public void Short_report_is_unknown()
    {
        CcTest.Parse<UnknownCommand>("85030509");
        Assert.Equal(4, CcRegistry.ImplementedVersion(CommandClasses.Association));
    }

    [Fact]
    public void All_destinations_cached_removes_duplicates()
    {
        Dictionary<ValueId, object?> values = new()
        {
            [AssociationCc.GroupCount()] = 2,
            [AssociationCc.NodeIds(1)] = (IReadOnlyList<int>)[1, 1, 3],
        };
        var all = AssociationCc.AllDestinationsCached(values.GetValueOrDefault);
        Assert.Equal([1, 3], all[1]);
        Assert.Empty(all[2]);
    }
}

public class MultiChannelAssociationCcTests
{
    private static readonly EndpointAddress[] TwoEndpoints = [new(5, 1), EndpointAddress.Mask(7, [1, 2, 3, 5, 7])];

    [Fact]
    public void Supported_groupings_get_and_report()
    {
        Assert.Equal("8E05", CcTest.Hex(new MultiChannelAssociationSupportedGroupingsGet()));
        var report = CcTest.Parse<MultiChannelAssociationSupportedGroupingsReport>("8E0607");
        Assert.Equal(7, report.GroupCount);
        Assert.Equal(7, CcTest.Values(report)[MultiChannelAssociationCc.GroupCount()]);
    }

    [Fact]
    public void Set_serializes_nodes_endpoints_and_both()
    {
        Assert.Equal("8E0105010205", CcTest.Hex(new MultiChannelAssociationSet(5, nodeIds: [1, 2, 5])));
        Assert.Equal("8E0105000501" + "07D7", CcTest.Hex(new MultiChannelAssociationSet(5, endpoints: TwoEndpoints)));
        Assert.Equal("8E0105010203000501" + "07D7", CcTest.Hex(new MultiChannelAssociationSet(5, [1, 2, 3], TwoEndpoints)));
        Assert.Throws<ArgumentException>(() => new MultiChannelAssociationSet(0, [1]));
        Assert.Throws<ArgumentException>(() => new MultiChannelAssociationSet(1, [233]));
    }

    [Fact]
    public void Get_and_remove_serialize()
    {
        Assert.Equal("8E0209", CcTest.Hex(new MultiChannelAssociationGet(9)));
        Assert.Equal("8E0405010205", CcTest.Hex(new MultiChannelAssociationRemove(5, [1, 2, 5])));
        Assert.Equal("8E0405000501" + "07D7", CcTest.Hex(new MultiChannelAssociationRemove(5, endpoints: TwoEndpoints)));
        Assert.Equal("8E0405010203000501" + "07D7", CcTest.Hex(new MultiChannelAssociationRemove(5, [1, 2, 3], TwoEndpoints)));
        Assert.Equal("8E0405", CcTest.Hex(new MultiChannelAssociationRemove(5)));
        Assert.Equal("8E0400", CcTest.Hex(new MultiChannelAssociationRemove()));
    }

    [Fact]
    public void Report_parses_node_ids_only()
    {
        var report = CcTest.Parse<MultiChannelAssociationReport>("8E030509000102" + "05");
        Assert.Equal(5, report.GroupId);
        Assert.Equal(9, report.MaxNodes);
        Assert.Equal(0, report.ReportsToFollow);
        Assert.Equal([1, 2, 5], report.NodeIds);
        Assert.Empty(report.Endpoints);
    }

    [Fact]
    public void Report_parses_endpoints_only()
    {
        var report = CcTest.Parse<MultiChannelAssociationReport>("8E030509000005010" + "7D7");
        Assert.Empty(report.NodeIds);
        Assert.Equal(2, report.Endpoints.Count);
        Assert.Equal(new EndpointAddress(5, 1), report.Endpoints[0]);
        Assert.Equal(7, report.Endpoints[1].NodeId);
        Assert.Equal([1, 2, 3, 5, 7], report.Endpoints[1].EndpointMask!);
    }

    [Fact]
    public void Report_parses_both_and_stores_values()
    {
        var report = CcTest.Parse<MultiChannelAssociationReport>("8E030509000105090005010" + "7D7");
        Assert.Equal([1, 5, 9], report.NodeIds);
        Assert.Equal(2, report.Endpoints.Count);
        Assert.Equal("8E030509000105090005010" + "7D7", CcTest.Hex(report));

        var values = CcTest.Values(report);
        Assert.Equal(9, values[MultiChannelAssociationCc.MaxNodes(5)]);
        Assert.Equal([1, 5, 9], Assert.IsAssignableFrom<IReadOnlyList<int>>(values[MultiChannelAssociationCc.NodeIds(5)]));
        Assert.Same(report.Endpoints, values[MultiChannelAssociationCc.Endpoints(5)]);
        Assert.True(new MultiChannelAssociationGet(5).IsExpectedReport(report));
        Assert.False(new MultiChannelAssociationGet(1).IsExpectedReport(report));
    }

    [Fact]
    public void Received_set_and_remove_parse()
    {
        var set = CcTest.Parse<MultiChannelAssociationSet>("8E0105010203000501" + "07D7");
        Assert.Equal([1, 2, 3], set.NodeIds);
        Assert.Equal(2, set.Endpoints.Count);
        var remove = CcTest.Parse<MultiChannelAssociationRemove>("8E0400");
        Assert.Null(remove.GroupId);
    }

    [Fact]
    public void Report_segments_merge()
    {
        var first = CcTest.Parse<MultiChannelAssociationReport>("8E03010A01" + "02" + "00" + "0301");
        var last = CcTest.Parse<MultiChannelAssociationReport>("8E03010A00" + "04" + "00" + "0502");
        var merged = MultiChannelAssociationReport.Merge([first, last]);
        Assert.Equal([2, 4], merged.NodeIds);
        Assert.Equal([new EndpointAddress(3, 1), new EndpointAddress(5, 2)], merged.Endpoints);
    }

    [Fact]
    public void All_destinations_cached_expands_masks()
    {
        Dictionary<ValueId, object?> values = new()
        {
            [MultiChannelAssociationCc.GroupCount()] = 1,
            [MultiChannelAssociationCc.NodeIds(1)] = (IReadOnlyList<int>)[1],
            [MultiChannelAssociationCc.Endpoints(1)] = (IReadOnlyList<EndpointAddress>)[new(1, 0), EndpointAddress.Mask(4, [1, 2]), new(1, 0)],
        };
        var all = MultiChannelAssociationCc.AllDestinationsCached(values.GetValueOrDefault)[1];
        Assert.Equal([((byte)1, (byte?)null), (1, 0), (4, 1), (4, 2)], all);
    }
}

public class AssociationGroupInfoCcTests
{
    [Fact]
    public void Name_get_and_report()
    {
        Assert.Equal("590107", CcTest.Hex(new AssociationGroupInfoNameGet(7)));
        var report = CcTest.Parse<AssociationGroupInfoNameReport>("59020706666F6F626172");
        Assert.Equal(7, report.GroupId);
        Assert.Equal("foobar", report.Name);
        Assert.Equal("foobar", CcTest.Values(report)[AssociationGroupInfoCc.GroupName(7)]);
        Assert.True(new AssociationGroupInfoNameGet(7).IsExpectedReport(report));
        Assert.False(new AssociationGroupInfoNameGet(1).IsExpectedReport(report));
        Assert.Equal("59020706666F6F626172", CcTest.Hex(report));
    }

    [Fact]
    public void Name_report_cuts_at_nul_and_rejects_long_names()
    {
        Assert.Equal("foo", CcTest.Parse<AssociationGroupInfoNameReport>("59020105666F6F0000").Name);
        CcTest.Parse<UnknownCommand>("5902012B" + new string('6', 86));
    }

    [Fact]
    public void Info_get_flags()
    {
        Assert.Equal("59030007", CcTest.Hex(new AssociationGroupInfoInfoGet(7)));
        Assert.Equal("59038007", CcTest.Hex(new AssociationGroupInfoInfoGet(7, refreshCache: true)));
        Assert.Equal("59034000", CcTest.Hex(new AssociationGroupInfoInfoGet(7, listMode: true)));
        var parsed = CcTest.Parse<AssociationGroupInfoInfoGet>("5903C000");
        Assert.True(parsed.ListMode);
        Assert.True(parsed.RefreshCache);
    }

    [Fact]
    public void Info_report_parses_profiles()
    {
        var report = CcTest.Parse<AssociationGroupInfoInfoReport>("5904C2" + "01000001000000" + "02002001000000");
        Assert.True(report.IsListMode);
        Assert.True(report.HasDynamicInfo);
        Assert.Equal(2, report.Groups.Count);
        Assert.Equal(1, report.Groups[0].GroupId);
        Assert.Equal(AssociationGroupInfoProfiles.GeneralLifeline, report.Groups[0].Profile);
        Assert.Equal(2, report.Groups[1].GroupId);
        Assert.Equal(AssociationGroupInfoProfiles.ControlKey01, report.Groups[1].Profile);

        var values = CcTest.Values(report);
        Assert.Equal(true, values[AssociationGroupInfoCc.HasDynamicInfo()]);
        Assert.Equal(new AssociationGroupInfo(0, 0x0001, 0), values[AssociationGroupInfoCc.GroupInfo(1)]);
        Assert.Equal("5904C2" + "01000001000000" + "02002001000000", CcTest.Hex(report));

        Assert.True(new AssociationGroupInfoInfoGet(2).IsExpectedReport(report));
        // Some endpoints answer with no groups.
        Assert.True(new AssociationGroupInfoInfoGet(3).IsExpectedReport(CcTest.Parse<AssociationGroupInfoInfoReport>("590400")));
    }

    [Fact]
    public void Command_list_get_and_report()
    {
        Assert.Equal("59058006", CcTest.Hex(new AssociationGroupInfoCommandListGet(6, allowCache: true)));
        Assert.Equal("59050006", CcTest.Hex(new AssociationGroupInfoCommandListGet(6, allowCache: false)));

        var report = new AssociationGroupInfoCommandListReport(1, new Dictionary<CommandClasses, IReadOnlyList<byte>>
        {
            [CommandClasses.DeviceResetLocally] = [DeviceResetLocallyCc.Notification],
        });
        Assert.Equal("590601025A01", CcTest.Hex(report));
    }

    [Fact]
    public void Command_list_report_parses_extended_ccs()
    {
        var report = CcTest.Parse<AssociationGroupInfoCommandListReport>("5906070520" + "01F10005");
        Assert.Equal(7, report.GroupId);
        Assert.Equal([CommandClasses.Basic, CommandClasses.SecurityMark], report.Commands.Keys);
        Assert.Equal([BasicCc.Set], report.Commands[CommandClasses.Basic]);
        Assert.Equal([0x05], report.Commands[CommandClasses.SecurityMark]);
        Assert.Same(report.Commands, CcTest.Values(report)[AssociationGroupInfoCc.IssuedCommands(7)]);
        Assert.Equal("5906070520" + "01F10005", CcTest.Hex(report));

        // A truncated entry at the end is ignored.
        var truncated = CcTest.Parse<AssociationGroupInfoCommandListReport>("590601032001F1");
        Assert.Single(truncated.Commands);
    }

    [Fact]
    public void Unknown_command_stays_unknown()
    {
        CcTest.Parse<UnknownCommand>("59FF");
        Assert.Equal(3, CcRegistry.ImplementedVersion(CommandClasses.AssociationGroupInformation));
    }
}

/// <summary>A node that keeps association groups and answers like a real device (Association and MCA share node lists).</summary>
internal sealed class FakeAssociationDevice
{
    public int AssocGroupCount { get; set; } = 3;
    public int McGroupCount { get; set; }
    public int MaxNodes { get; set; } = 5;
    public Dictionary<int, List<byte>> Nodes { get; } = [];
    public Dictionary<int, List<EndpointAddress>> Endpoints { get; } = [];
    public ushort? Group1Profile { get; set; }

    private List<byte> NodesOf(int g) => Nodes.TryGetValue(g, out var l) ? l : Nodes[g] = [];
    private List<EndpointAddress> EndpointsOf(int g) => Endpoints.TryGetValue(g, out var l) ? l : Endpoints[g] = [];

    public CommandClass? Respond(CommandClass get) => get switch
    {
        AssociationSupportedGroupingsGet => new AssociationSupportedGroupingsReport(AssocGroupCount),
        AssociationGet g => new AssociationReport(g.GroupId, MaxNodes, [.. NodesOf(g.GroupId)]),
        MultiChannelAssociationSupportedGroupingsGet => new MultiChannelAssociationSupportedGroupingsReport(McGroupCount),
        MultiChannelAssociationGet g => new MultiChannelAssociationReport(g.GroupId, MaxNodes, [.. NodesOf(g.GroupId)], [.. EndpointsOf(g.GroupId)]),
        AssociationGroupInfoInfoGet i when Group1Profile is { } p =>
            new AssociationGroupInfoInfoReport(false, false, [new(i.GroupId, new AssociationGroupInfo(0, p, 0))]),
        _ => null,
    };

    public void Apply(CommandClass command)
    {
        switch (command)
        {
            case AssociationSet s:
                NodesOf(s.GroupId).AddRange(s.NodeIds.Except(NodesOf(s.GroupId)));
                break;
            case AssociationRemove r:
                NodesOf(r.GroupId!.Value).RemoveAll(n => r.NodeIds!.Contains(n));
                break;
            case MultiChannelAssociationSet s:
                NodesOf(s.GroupId).AddRange(s.NodeIds.Except(NodesOf(s.GroupId)));
                EndpointsOf(s.GroupId).AddRange(s.Endpoints);
                break;
            case MultiChannelAssociationRemove r:
                NodesOf(r.GroupId!.Value).RemoveAll(n => r.NodeIds?.Contains(n) == true);
                EndpointsOf(r.GroupId!.Value).RemoveAll(e => r.Endpoints?.Contains(e) == true);
                break;
        }
    }

    public ManagementInterviewFake Context(CommandClasses cc, byte version, params CommandClasses[] supported)
    {
        var ctx = new ManagementInterviewFake(cc, version, supported) { };
        ctx.Responder = Respond;
        ctx.OnSend = Apply;
        return ctx;
    }
}

public class AssociationInterviewTests
{
    [Fact]
    public void Association_interview_queries_groups_and_assigns_the_lifeline()
    {
        var device = new FakeAssociationDevice();
        device.Nodes[2] = [7];
        var ctx = device.Context(CommandClasses.Association, 3, CommandClasses.Association, CommandClasses.ZWavePlusInfo);

        ctx.Interview();

        Assert.Equal(3, ctx.Values[AssociationCc.GroupCount()]);
        Assert.Equal([7], Assert.IsAssignableFrom<IReadOnlyList<int>>(ctx.Values[AssociationCc.NodeIds(2)]));
        var set = Assert.Single(ctx.SentOf<AssociationSet>());
        Assert.Equal(1, set.GroupId);
        Assert.Equal([1], set.NodeIds);
        Assert.Equal([1], device.Nodes[1]);
        Assert.Equal(true, ctx.Values[AssociationCc.HasLifeline()]);
        // The lifeline is read back after setting it.
        Assert.Equal([1], Assert.IsAssignableFrom<IReadOnlyList<int>>(ctx.Values[AssociationCc.NodeIds(1)]));
    }

    [Fact]
    public void Association_interview_keeps_an_existing_lifeline()
    {
        var device = new FakeAssociationDevice();
        device.Nodes[1] = [1];
        var ctx = device.Context(CommandClasses.Association, 2, CommandClasses.Association, CommandClasses.ZWavePlusInfo);

        ctx.Interview();

        Assert.Empty(ctx.SentOf<AssociationSet>());
        Assert.Equal(true, ctx.Values[AssociationCc.HasLifeline()]);
    }

    [Fact]
    public void Without_zwave_plus_or_agi_there_is_no_lifeline()
    {
        var device = new FakeAssociationDevice();
        var ctx = device.Context(CommandClasses.Association, 2, CommandClasses.Association);

        ctx.Interview();

        Assert.Empty(ctx.SentOf<AssociationSet>());
        Assert.Equal(false, ctx.Values[AssociationCc.HasLifeline()]);
    }

    [Fact]
    public void Agi_lifeline_profile_is_the_last_resort()
    {
        var device = new FakeAssociationDevice { Group1Profile = AssociationGroupInfoProfiles.GeneralLifeline };
        var ctx = device.Context(CommandClasses.Association, 2, CommandClasses.Association, CommandClasses.AssociationGroupInformation);

        ctx.Interview();

        var info = Assert.Single(ctx.SentOf<AssociationGroupInfoInfoGet>());
        Assert.True(info.RefreshCache);
        Assert.Equal(1, info.GroupId);
        Assert.Single(ctx.SentOf<AssociationSet>());
        Assert.Equal(true, ctx.Values[AssociationCc.HasLifeline()]);
    }

    [Fact]
    public void Association_interview_defers_the_lifeline_to_multi_channel_association()
    {
        var device = new FakeAssociationDevice();
        var ctx = device.Context(CommandClasses.Association, 2,
            CommandClasses.Association, CommandClasses.MultiChannelAssociation, CommandClasses.ZWavePlusInfo);

        ctx.Interview();

        Assert.Equal(3, ctx.SentOf<AssociationGet>().Count);
        Assert.Empty(ctx.SentOf<AssociationSet>());
        Assert.False(ctx.Values.ContainsKey(AssociationCc.HasLifeline()));
    }

    [Fact]
    public void Association_interview_fails_when_the_groupings_query_times_out()
    {
        var ctx = new ManagementInterviewFake(CommandClasses.Association, 2, CommandClasses.Association);
        var result = CcRegistry.Get(CommandClasses.Association)!.Interviewer!.InterviewAsync(ctx, CancellationToken.None).GetAwaiter().GetResult();
        Assert.True(result.IsFailure);
        Assert.Single(ctx.Sent);
        Assert.Equal([CommandClasses.ZWavePlusInfo, CommandClasses.MultiChannel],
            CcRegistry.Get(CommandClasses.Association)!.Interviewer!.DependsOn);
    }

    [Fact]
    public void Multi_channel_root_without_endpoint_associations_gets_an_endpoint_lifeline()
    {
        var device = new FakeAssociationDevice { McGroupCount = 2, AssocGroupCount = 2 };
        // An association from another controller to our endpoint 2 must be cleaned up.
        device.Endpoints[1] = [new EndpointAddress(1, 2)];
        var ctx = device.Context(CommandClasses.MultiChannelAssociation, 3,
            CommandClasses.Association, CommandClasses.MultiChannelAssociation, CommandClasses.ZWavePlusInfo, CommandClasses.MultiChannel);
        ctx.Versions[CommandClasses.MultiChannelAssociation] = 3;
        ctx.Values[MultiChannelCc.EndpointCcs(1)] = new[] { CommandClasses.BinarySwitch };
        ctx.Values[MultiChannelCc.EndpointCcs(2)] = new[] { CommandClasses.BinarySwitch };
        ctx.Values[AssociationCc.GroupCount()] = 2;
        ctx = WithEndpoints(ctx, device, [1, 2]);

        ctx.Interview();

        var remove = Assert.Single(ctx.SentOf<MultiChannelAssociationRemove>());
        Assert.Equal([new EndpointAddress(1, 2)], remove.Endpoints!);
        var set = Assert.Single(ctx.SentOf<MultiChannelAssociationSet>());
        Assert.Equal(1, set.GroupId);
        Assert.Empty(set.NodeIds);
        Assert.Equal([new EndpointAddress(1, 0)], set.Endpoints);
        Assert.Empty(ctx.SentOf<AssociationSet>());
        Assert.Equal([new EndpointAddress(1, 0)], device.Endpoints[1]);
        Assert.Equal(true, ctx.Values[AssociationCc.HasLifeline()]);
    }

    [Fact]
    public void Multi_channel_association_without_multi_channel_uses_a_node_association()
    {
        var device = new FakeAssociationDevice { McGroupCount = 1, AssocGroupCount = 3 };
        var ctx = device.Context(CommandClasses.MultiChannelAssociation, 3,
            CommandClasses.Association, CommandClasses.MultiChannelAssociation, CommandClasses.ZWavePlusInfo);
        ctx.Versions[CommandClasses.MultiChannelAssociation] = 3;
        ctx.Values[AssociationCc.GroupCount()] = 3;
        ctx.Values[AssociationCc.MaxNodes(1)] = 5;

        ctx.Interview();

        // Group 1 through MCA, groups 2 and 3 only exist as Association groups.
        Assert.Single(ctx.SentOf<MultiChannelAssociationGet>(), g => g.GroupId == 1);
        Assert.Equal([2, 3], ctx.SentOf<AssociationGet>().Select(g => g.GroupId).Take(2));
        var set = Assert.Single(ctx.SentOf<AssociationSet>());
        Assert.Equal([1], set.NodeIds);
        Assert.Empty(ctx.SentOf<MultiChannelAssociationSet>());
        Assert.Equal(true, ctx.Values[AssociationCc.HasLifeline()]);
    }

    [Fact]
    public void Endpoint_association_replaces_a_node_association_on_mca_v3_without_association_cc()
    {
        // Only MCA, the node association via MCA fails (device ignores node destinations): falls back to endpoint 0.
        var device = new FakeAssociationDevice { McGroupCount = 1, AssocGroupCount = 0 };
        var ctx = device.Context(CommandClasses.MultiChannelAssociation, 3,
            CommandClasses.MultiChannelAssociation, CommandClasses.ZWavePlusInfo, CommandClasses.MultiChannel);
        ctx.Versions[CommandClasses.MultiChannelAssociation] = 3;
        ctx.OnSend = c =>
        {
            if (c is MultiChannelAssociationSet { NodeIds.Count: > 0 }) return;
            device.Apply(c);
        };

        ctx.Interview();

        var sets = ctx.SentOf<MultiChannelAssociationSet>();
        Assert.Equal(2, sets.Count);
        Assert.Equal([1], sets[0].NodeIds);
        Assert.Equal([new EndpointAddress(1, 0)], sets[1].Endpoints);
        Assert.Equal(true, ctx.Values[AssociationCc.HasLifeline()]);
    }

    private static ManagementInterviewFake WithEndpoints(ManagementInterviewFake source, FakeAssociationDevice device, byte[] endpoints)
    {
        var ctx = new ManagementInterviewFake(source.CommandClass, source.Version, [.. source.Supported])
        {
            EndpointIndexes = endpoints,
            Responder = device.Respond,
            OnSend = device.Apply,
        };
        foreach (var (k, v) in source.Values) ctx.Values[k] = v;
        foreach (var (k, v) in source.Versions) ctx.Versions[k] = v;
        return ctx;
    }

    [Fact]
    public void Agi_interview_queries_names_command_lists_and_info()
    {
        var ctx = new ManagementInterviewFake(CommandClasses.AssociationGroupInformation, 3,
            CommandClasses.Association, CommandClasses.AssociationGroupInformation)
        {
            Responder = get => get switch
            {
                AssociationGroupInfoNameGet n => new AssociationGroupInfoNameReport(n.GroupId, n.GroupId == 1 ? "Lifeline" : "On/Off"),
                AssociationGroupInfoCommandListGet c => new AssociationGroupInfoCommandListReport(c.GroupId,
                    new Dictionary<CommandClasses, IReadOnlyList<byte>> { [CommandClasses.Basic] = [BasicCc.Set] }),
                AssociationGroupInfoInfoGet i => new AssociationGroupInfoInfoReport(false, true,
                    [new(i.GroupId, new AssociationGroupInfo(0, i.GroupId == 1 ? AssociationGroupInfoProfiles.GeneralLifeline : AssociationGroupInfoProfiles.ControlKey01, 0))]),
                _ => null,
            },
        };
        ctx.Values[AssociationCc.GroupCount()] = 2;

        ctx.Interview();

        Assert.Equal("Lifeline", ctx.Values[AssociationGroupInfoCc.GroupName(1)]);
        Assert.Equal("On/Off", ctx.Values[AssociationGroupInfoCc.GroupName(2)]);
        Assert.All(ctx.SentOf<AssociationGroupInfoCommandListGet>(), c => Assert.True(c.AllowCache));
        Assert.Equal(AssociationGroupInfoProfiles.ControlKey01,
            Assert.IsType<AssociationGroupInfo>(ctx.Values[AssociationGroupInfoCc.GroupInfo(2)]).Profile);
        Assert.Equal(true, ctx.Values[AssociationGroupInfoCc.HasDynamicInfo()]);
        // Interview: info without refresh; once dynamic info is known, a refresh asks the node to refresh its cache.
        Assert.All(ctx.SentOf<AssociationGroupInfoInfoGet>(), i => Assert.False(i.RefreshCache));
        Assert.Equal([1, 2], AssociationGroupInfoCc.FindGroupsForIssuedCommand(ctx, CommandClasses.Basic, BasicCc.Set));
        Assert.Empty(AssociationGroupInfoCc.FindGroupsForIssuedCommand(ctx, CommandClasses.Basic, BasicCc.Get));

        ctx.Sent.Clear();
        CcRegistry.Get(CommandClasses.AssociationGroupInformation)!.Interviewer!.RefreshValuesAsync(ctx, CancellationToken.None).GetAwaiter().GetResult();
        Assert.Equal(2, ctx.Sent.Count);
        Assert.All(ctx.SentOf<AssociationGroupInfoInfoGet>(), i => Assert.True(i.RefreshCache));
    }

    [Fact]
    public void Agi_group_count_prefers_multi_channel_association()
    {
        var ctx = new ManagementInterviewFake(CommandClasses.AssociationGroupInformation, 3,
            CommandClasses.Association, CommandClasses.MultiChannelAssociation);
        ctx.Values[AssociationCc.GroupCount()] = 4;
        ctx.Values[MultiChannelAssociationCc.GroupCount()] = 2;
        Assert.Equal(2, AssociationGroupInfoCc.AssociationGroupCount(ctx));
        ctx.Values[MultiChannelAssociationCc.GroupCount()] = 0;
        Assert.Equal(4, AssociationGroupInfoCc.AssociationGroupCount(ctx));
    }
}
