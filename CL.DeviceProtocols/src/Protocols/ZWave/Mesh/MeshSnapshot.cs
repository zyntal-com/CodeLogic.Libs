using CL.DeviceProtocols.Protocols.ZWave.Nodes;

namespace CL.DeviceProtocols.Protocols.ZWave.Mesh;

/// <summary>One node as the mesh analyzer sees it: plain facts, no live objects.</summary>
/// <param name="Id">The node ID.</param>
/// <param name="Name">A name to show (device name, or "Node 7").</param>
/// <param name="IsController">Whether this is the controller.</param>
/// <param name="IsRepeater">Whether the node can repeat frames for others (a listening, routing node).</param>
/// <param name="IsSleeping">Whether the node is a battery device that sleeps between wake-ups.</param>
/// <param name="Status">Whether the node answers.</param>
/// <param name="BatteryPercent">The battery level, when known.</param>
/// <param name="Neighbors">The neighbour table the controller holds, or null when it was not read.</param>
/// <param name="NeighborsUpdatedAt">When the table was read.</param>
/// <param name="Statistics">Counters, signal strength and routes.</param>
/// <param name="MoveSuspicion">Why the node is thought to have moved, or null.</param>
/// <param name="LastSeen">When a frame last came from the node.</param>
/// <param name="WakeUpIntervalSeconds">How often a sleeping node wakes up, when known.</param>
public sealed record MeshNode(ushort Id, string Name, bool IsController, bool IsRepeater, bool IsSleeping, NodeStatus Status,
    int? BatteryPercent, IReadOnlyList<ushort>? Neighbors, DateTimeOffset? NeighborsUpdatedAt, NodeStatistics Statistics,
    MoveSuspicion? MoveSuspicion, DateTimeOffset? LastSeen, int? WakeUpIntervalSeconds);

/// <summary>The whole network at one moment, as the input of <see cref="MeshAnalyzer"/>.</summary>
/// <param name="At">When the snapshot was taken.</param>
/// <param name="ControllerId">The controller's node ID.</param>
/// <param name="Nodes">Every node, the controller included.</param>
public sealed record MeshSnapshot(DateTimeOffset At, ushort ControllerId, IReadOnlyList<MeshNode> Nodes);

/// <summary>How serious a finding is.</summary>
public enum FindingSeverity
{
    /// <summary>Worth knowing, nothing to do right now.</summary>
    Info,
    /// <summary>Something that can cause trouble.</summary>
    Warning,
    /// <summary>Something that is probably causing trouble now.</summary>
    Problem,
}

/// <summary>What would help with a finding.</summary>
public enum SuggestedAction
{
    /// <summary>Nothing the library can do.</summary>
    None,
    /// <summary>Read the neighbour tables again (free, sends nothing).</summary>
    RefreshNeighbors,
    /// <summary>Ask the node to find its neighbours again (a battery node must be awake).</summary>
    UpdateNeighbors,
    /// <summary>Rebuild the node's routes: neighbour update and new return routes (a battery node must be awake).</summary>
    RebuildRoutes,
    /// <summary>Add a mains-powered node that can repeat, between the nodes named.</summary>
    AddRepeater,
    /// <summary>Move the node closer to the controller or to a repeater.</summary>
    MoveNode,
    /// <summary>Check the power or battery of the node.</summary>
    CheckPower,
}

/// <summary>A problem or hint found in the mesh.</summary>
/// <param name="Code">A stable code, e.g. <c>isolated</c>.</param>
/// <param name="Severity">How serious it is.</param>
/// <param name="Nodes">The nodes it is about.</param>
/// <param name="Title">A short sentence.</param>
/// <param name="Why">The reason, in plain words.</param>
/// <param name="Action">What would help.</param>
public sealed record MeshFinding(string Code, FindingSeverity Severity, IReadOnlyList<ushort> Nodes, string Title, string Why, SuggestedAction Action);

/// <summary>What the analyzer concluded about one node.</summary>
/// <param name="Id">The node ID.</param>
/// <param name="Hops">The hops from the controller (1 = direct), or null when unknown.</param>
/// <param name="HopsEstimated">True when <paramref name="Hops"/> comes from the neighbour tables, not from a real route.</param>
/// <param name="Score">0 to 100; 100 is a node with nothing to remark.</param>
/// <param name="Worst">The most serious finding about it, or null.</param>
/// <param name="Findings">The codes of the findings about it.</param>
public sealed record MeshNodeAnalysis(ushort Id, int? Hops, bool HopsEstimated, int Score, FindingSeverity? Worst, IReadOnlyList<string> Findings);

/// <summary>The kind of a drawn link.</summary>
public enum MeshLinkKind
{
    /// <summary>Two nodes list each other (or one lists the other) as neighbours.</summary>
    Neighbor,
    /// <summary>A hop of a node's last working route.</summary>
    Main,
    /// <summary>A hop of a node's route before the last working one.</summary>
    Backup,
    /// <summary>The hop where a route failed.</summary>
    Failed,
}

/// <summary>A line between two nodes in a mesh drawing.</summary>
/// <param name="Kind">What the line stands for.</param>
/// <param name="From">One end (for a route hop, the end nearer the controller).</param>
/// <param name="To">The other end.</param>
/// <param name="OneWay">For a neighbour link: only <paramref name="From"/> lists <paramref name="To"/>.</param>
/// <param name="Rssi">The signal strength of a route hop in dBm, when measured.</param>
/// <param name="DataRate">The data rate of a route hop, when known.</param>
/// <param name="RoutesOf">The nodes whose routes use this hop.</param>
public sealed record MeshLink(MeshLinkKind Kind, ushort From, ushort To, bool OneWay, sbyte? Rssi, byte? DataRate, IReadOnlyList<ushort> RoutesOf);

/// <summary>The result of <see cref="MeshAnalyzer.Analyze"/>.</summary>
/// <param name="Score">0 to 100 for the whole mesh.</param>
/// <param name="Nodes">One entry per node except the controller.</param>
/// <param name="Findings">Everything found, most serious first.</param>
/// <param name="Links">The lines to draw.</param>
public sealed record MeshAnalysis(int Score, IReadOnlyList<MeshNodeAnalysis> Nodes, IReadOnlyList<MeshFinding> Findings, IReadOnlyList<MeshLink> Links);
