using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Management;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Driver;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;
using CL.DeviceProtocols.Protocols.ZWave.Serial;
using DeviceProtocols.Tests.Mocks;
using static DeviceProtocols.Tests.DeviceHandlerTests;

namespace DeviceProtocols.Tests;

/// <summary>Association groups: who a node controls by itself, the routes it needs for that, and what goes when a node leaves.</summary>
public class AssociationTests
{
    private const byte Own = (byte)MockNetwork.ControllerId;

    // A node with two groups of five places that remembers who is in them.
    private sealed class Node
    {
        public required ZWaveNode Driver { get; init; }
        public required MockNode Mock { get; init; }
        public Dictionary<int, List<byte>> Groups { get; } = new() { [1] = [Own], [2] = [] };
    }

    private static Node Add(Rig rig, ushort id, params CommandClasses[] ccs)
    {
        var mock = rig.Network.Add(new MockNode(id));
        var driver = rig.Driver.GetOrAddNode(id);
        var node = new Node { Driver = driver, Mock = mock };
        mock.Handler = c => c switch
        {
            AssociationSet set => Change(node.Groups[set.GroupId], l => l.AddRange(set.NodeIds)),
            AssociationRemove remove => Change(node.Groups[remove.GroupId!.Value], l => l.RemoveAll(n => remove.NodeIds!.Contains(n))),
            AssociationGet get => [new AssociationReport(get.GroupId, 5, [.. node.Groups[get.GroupId]])],
            _ => [],
        };
        driver.DeviceClass = new(0x04, 0x10, 0x01);
        driver.Status = NodeStatus.Alive;
        foreach (var cc in ccs.Append(CommandClasses.Association)) driver.SetCc(cc, new CcSupport(true, Version: 2));
        foreach (var c in SecurityClasses.Order) driver.SetSecurityClass(c, false);
        driver.SetValue(AssociationCc.GroupCount(), 2);
        foreach (var group in node.Groups.Keys)
        {
            driver.SetValue(AssociationCc.MaxNodes(group), 5);
            driver.SetValue(AssociationCc.NodeIds(group), node.Groups[group].Select(n => (int)n).ToArray());
        }
        driver.InterviewStage = InterviewStage.Complete;
        return node;

        static IEnumerable<CommandClass> Change(List<byte> list, Action<List<byte>> change)
        {
            change(list);
            return [];
        }
    }

    private static List<byte[]> Routes(Rig rig, FunctionType function)
    {
        lock (rig.Network.RouteRequests) return [.. rig.Network.RouteRequests.Where(r => r.Function == function).Select(r => r.Payload)];
    }

    private static ILinks Links(Rig rig, ushort id) => rig.Driver.GetDevice(id).ValueOrThrow().As<ILinks>()!;

    [Fact]
    public async Task A_switch_is_told_to_control_a_lamp_and_later_not_to()
    {
        await using var rig = await StartAsync();
        var wall = Add(rig, 5, CommandClasses.BinarySwitch);
        Add(rig, 7, CommandClasses.BinarySwitch);
        var lamp = rig.Driver.GetDevice(7).ValueOrThrow();
        var links = Links(rig, 5);
        Assert.Equal([1, 2], links.Groups.Select(g => g.Id));
        Assert.Equal("This controller", Assert.Single(links.Groups[0].Targets).Name);

        (await links.LinkAsync(2, lamp)).ThrowIfFailure();

        Assert.Equal([(byte)7], wall.Groups[2]);
        var target = Assert.Single(links.Groups[1].Targets);
        Assert.Equal(("7", lamp), (target.Address, target.Device));
        // It can only reach the lamp through others when it has a route to it.
        Assert.Equal([(byte)5, (byte)7], Assert.Single(Routes(rig, FunctionType.AssignReturnRoute)).Take(2));

        (await links.UnlinkAsync(2, target)).ThrowIfFailure();
        Assert.Empty(wall.Groups[2]);
        Assert.Empty(links.Groups[1].Targets);
    }

    [Fact]
    public async Task What_is_not_allowed_is_refused_before_anything_is_sent()
    {
        await using var rig = await StartAsync();
        var wall = Add(rig, 5, CommandClasses.BinarySwitch);
        var secure = Add(rig, 6, CommandClasses.BinarySwitch);
        secure.Driver.SetSecurityClass(SecurityClass.S2Authenticated, true);
        Add(rig, 7, CommandClasses.BinarySwitch);
        var links = Links(rig, 5);

        Assert.True(links.CanLink(2, rig.Driver.GetDevice(5).ValueOrThrow()).IsFailure); // itself
        Assert.True(links.CanLink(2, rig.Driver.GetDevice(6).ValueOrThrow()).IsFailure); // another security level
        Assert.True((await links.LinkAsync(9, rig.Driver.GetDevice(7).ValueOrThrow())).IsFailure); // no such group
        Assert.True((await rig.Driver.RemoveAssociationsAsync(5, 0, 1, [new(Own)])).IsFailure); // the lifeline
        Assert.True((await rig.Driver.AddAssociationsAsync(5, 0, 2, [new(7, 1)])).IsFailure); // endpoints need Multi Channel Association
        Assert.DoesNotContain(wall.Mock.Received, c => c is AssociationSet or AssociationRemove);
    }

    [Fact]
    public async Task A_full_group_takes_no_more()
    {
        await using var rig = await StartAsync();
        var wall = Add(rig, 5);
        wall.Driver.SetValue(AssociationCc.MaxNodes(2), 1);
        wall.Driver.SetValue(AssociationCc.NodeIds(2), new[] { 7 });
        Add(rig, 7);
        Add(rig, 8);

        Assert.True((await rig.Driver.AddAssociationsAsync(5, 0, 2, [new(8)])).IsFailure);
    }

    [Fact]
    public async Task A_device_that_is_removed_leaves_the_groups_of_others()
    {
        await using var rig = await StartAsync();
        var wall = Add(rig, 5);
        var gone = Add(rig, 7);
        (await rig.Driver.AddAssociationsAsync(5, 0, 2, [new(7)])).ThrowIfFailure();
        rig.Network.FailedNodes.Add(7);
        gone.Mock.Acks = false;

        (await rig.Driver.RemoveFailedNodeAsync(7)).ThrowIfFailure();

        for (var i = 0; i < 100 && rig.Driver.GetAssociationGroups(5)[1].Destinations.Count > 0; i++) await Task.Delay(20);
        Assert.Empty(rig.Driver.GetAssociationGroups(5)[1].Destinations);
        Assert.Empty(wall.Groups[2]);
    }

    [Fact]
    public async Task Rebuilding_routes_gives_back_those_to_the_associated_devices()
    {
        await using var rig = await StartAsync();
        Add(rig, 5);
        Add(rig, 7);
        (await rig.Driver.AddAssociationsAsync(5, 0, 2, [new(7)])).ThrowIfFailure();
        lock (rig.Network.RouteRequests) rig.Network.RouteRequests.Clear();

        (await rig.Driver.RebuildNodeRoutesAsync(5)).ThrowIfFailure();

        Assert.Equal([(byte)5, (byte)7], Assert.Single(Routes(rig, FunctionType.AssignReturnRoute)).Take(2));
    }

    [Fact]
    public async Task A_sleeping_device_has_its_wake_up_interval_as_a_setting()
    {
        await using var rig = await StartAsync();
        var node = Add(rig, 5, CommandClasses.WakeUp);
        node.Driver.Protocol = node.Mock.Protocol = node.Mock.Protocol with { IsListening = false };
        node.Driver.SetValue(WakeUpCc.WakeUpInterval, 3600);

        var setting = rig.Driver.GetDevice(5).ValueOrThrow().Settings.Single(s => s.Name == "WakeUpInterval");

        Assert.Equal("seconds", setting.Unit);
    }

    [Fact]
    public async Task The_groups_of_a_known_product_have_their_names_from_the_catalogue()
    {
        await using var rig = await StartAsync();
        var wall = Add(rig, 5, CommandClasses.BinarySwitch, CommandClasses.ManufacturerSpecific);
        Add(rig, 7, CommandClasses.BinarySwitch);
        wall.Driver.SetValue(ManufacturerSpecificCc.ManufacturerId, 0x027A);
        wall.Driver.SetValue(ManufacturerSpecificCc.ProductType, 0x7000);
        wall.Driver.SetValue(ManufacturerSpecificCc.ProductId, 0xA002);

        var device = rig.Driver.GetDevice(5).ValueOrThrow();
        var groups = device.As<ILinks>()!.Groups;

        Assert.Equal("Zooz", device.Info.Manufacturer);
        Assert.Equal([("Lifeline", true), ("On/Off Control", false)], groups.Select(g => (g.Label, g.IsLifeline)));
        (await device.As<ILinks>()!.LinkAsync(2, rig.Driver.GetDevice(7).ValueOrThrow())).ThrowIfFailure();
        Assert.Equal([(byte)7], wall.Groups[2]);
    }
}
