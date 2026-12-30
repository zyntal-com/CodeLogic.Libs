namespace CL.DeviceProtocols;

/// <summary>What a line on the map stands for.</summary>
public enum MapLinkKind
{
    /// <summary>The two can hear each other.</summary>
    Neighbor,
    /// <summary>Messages go this way.</summary>
    Route,
    /// <summary>Messages went this way before; it is tried when the route fails.</summary>
    Backup,
    /// <summary>Messages could not go this way the last time.</summary>
    Failed,
}

/// <summary>How serious a finding is.</summary>
public enum MapSeverity
{
    /// <summary>Good to know.</summary>
    Info,
    /// <summary>It works, but could be better.</summary>
    Warning,
    /// <summary>Something does not work, or only sometimes.</summary>
    Problem,
}

/// <summary>What would help.</summary>
public enum MapAction
{
    /// <summary>Nothing to do.</summary>
    None,
    /// <summary>Read the map again.</summary>
    Refresh,
    /// <summary>Find new routes: <see cref="Network.RepairAsync"/>.</summary>
    Repair,
    /// <summary>Put a device that is always on between them.</summary>
    AddRepeater,
    /// <summary>Move the device, or the stick.</summary>
    Move,
    /// <summary>Check its power or battery.</summary>
    CheckPower,
}

/// <summary>A device on the map.</summary>
/// <param name="Address">Its address.</param>
/// <param name="Name">What it is called.</param>
public sealed record MapNode(string Address, string Name)
{
    /// <summary>Whether it is the controller.</summary>
    public bool IsController { get; init; }
    /// <summary>Whether it passes on messages of others.</summary>
    public bool IsRepeater { get; init; }
    /// <summary>Whether it sleeps most of the time.</summary>
    public bool IsSleeping { get; init; }
    /// <summary>Whether it answers.</summary>
    public bool IsOnline { get; init; } = true;
    /// <summary>How many steps it is away from the controller, 1 for direct; null when that is not known.</summary>
    public int? Hops { get; init; }
    /// <summary>0 to 100 for how well it is connected, or null when that is not known.</summary>
    public int? Score { get; init; }
    /// <summary>The strength of its signal in dBm, or null.</summary>
    public int? Signal { get; init; }
    /// <summary>How long an answer takes in milliseconds, or null.</summary>
    public int? RoundTripMs { get; init; }
    /// <summary>When it was last heard, or null.</summary>
    public DateTimeOffset? LastSeen { get; init; }
}

/// <summary>A line on the map.</summary>
/// <param name="Kind">What it stands for.</param>
/// <param name="From">One end; of a route the one nearer to the controller.</param>
/// <param name="To">The other end.</param>
/// <param name="Signal">The strength of the signal in dBm, or null.</param>
public sealed record MapLink(MapLinkKind Kind, string From, string To, int? Signal = null);

/// <summary>Something about the network that is worth telling.</summary>
/// <param name="Code">What it is, in code.</param>
/// <param name="Severity">How serious it is.</param>
/// <param name="Addresses">The devices it is about.</param>
/// <param name="Title">A short sentence.</param>
/// <param name="Why">The reason, in plain words.</param>
/// <param name="Action">What would help.</param>
public sealed record MapFinding(string Code, MapSeverity Severity, IReadOnlyList<string> Addresses, string Title, string Why, MapAction Action);

/// <summary>How the devices of a network are connected, the same for every protocol whose devices pass on messages.</summary>
/// <param name="At">When it was made.</param>
/// <param name="Score">0 to 100 for the whole network, or null when that is not known.</param>
/// <param name="Nodes">The controller and all devices.</param>
/// <param name="Links">The lines.</param>
/// <param name="Findings">What was found, the most serious first.</param>
public sealed record NetworkMap(DateTimeOffset At, int? Score, IReadOnlyList<MapNode> Nodes, IReadOnlyList<MapLink> Links, IReadOnlyList<MapFinding> Findings);

/// <summary>How well a device was reached in a test.</summary>
/// <param name="Sent">How many messages were sent.</param>
/// <param name="Received">How many of them arrived.</param>
/// <param name="AverageMs">How long they took, or null.</param>
/// <param name="Signal">The strength of the signal in dBm, or null.</param>
public sealed record LinkTest(int Sent, int Received, int? AverageMs, int? Signal);

/// <summary>How far a repair is.</summary>
/// <param name="Done">How many devices are done.</param>
/// <param name="Total">How many there are.</param>
/// <param name="Address">The device it is about, or null.</param>
/// <param name="Message">What happened.</param>
public sealed record RepairProgress(int Done, int Total, string? Address, string Message);

/// <summary>How a repair ended.</summary>
/// <param name="Repaired">How many devices have new routes.</param>
/// <param name="Failed">The devices without, and why.</param>
/// <param name="WasStopped">Whether it was stopped before the end.</param>
public sealed record RepairResult(int Repaired, IReadOnlyDictionary<string, string> Failed, bool WasStopped);
