namespace CL.DeviceProtocols.Protocols.ZWave.Nodes;

/// <summary>A route a frame took to a node, as the controller reported it in the transmit report.</summary>
/// <param name="Repeaters">The repeaters between the controller and the node (empty for a direct route).</param>
/// <param name="DataRate">The data rate the route used (1 = 9.6k, 2 = 40k, 3 = 100k, 4 = Long Range).</param>
/// <param name="Rssi">The signal strength of the acknowledgement at the controller in dBm, or null when not measured.</param>
/// <param name="RepeaterRssi">The signal strength at each repeater in dBm (same order as <paramref name="Repeaters"/>), when measured.</param>
/// <param name="FailedBetween">Two nodes between which the route failed, when the controller named them.</param>
public sealed record RouteStatistics(IReadOnlyList<byte> Repeaters, byte DataRate, sbyte? Rssi, IReadOnlyList<sbyte> RepeaterRssi,
    (byte From, byte To)? FailedBetween = null)
{
    /// <summary>The number of hops from the controller to the node (1 for a direct route).</summary>
    public int Hops => Repeaters.Count + 1;

    /// <summary>Whether two routes use the same repeaters, data rate and failed hop (signal strength is not compared).</summary>
    public bool SameShape(RouteStatistics? other) => other is not null
        && Repeaters.SequenceEqual(other.Repeaters) && DataRate == other.DataRate && FailedBetween == other.FailedBetween;
}

/// <summary>What the controller has learned about how a node can be reached (zwave-js <c>NodeStatistics</c>).</summary>
/// <param name="CommandsTx">Frames sent to the node that it acknowledged.</param>
/// <param name="CommandsDroppedTx">Frames sent to the node that it did not acknowledge.</param>
/// <param name="CommandsRx">Frames received from the node.</param>
/// <param name="RoundTripMs">How long the last acknowledged frame took, in milliseconds (10 ms resolution), or null.</param>
/// <param name="Rssi">The signal strength of the node's acknowledgements, smoothed (0.75 old, 0.25 new), in dBm.</param>
/// <param name="Lwr">The last working route.</param>
/// <param name="Nlwr">The route before the last working route.</param>
/// <param name="UpdatedAt">When a transmit report last changed these statistics; null when nothing was recorded.</param>
public sealed record NodeStatistics(int CommandsTx, int CommandsDroppedTx, int CommandsRx, int? RoundTripMs, sbyte? Rssi,
    RouteStatistics? Lwr, RouteStatistics? Nlwr, DateTimeOffset? UpdatedAt)
{
    /// <summary>No statistics yet.</summary>
    public static NodeStatistics Empty { get; } = new(0, 0, 0, null, null, null, null, null);
}

/// <summary>Why a node is thought to have moved since the controller last knew its surroundings.</summary>
/// <param name="At">When the change was noticed.</param>
/// <param name="Reasons">What changed, in plain words.</param>
public sealed record MoveSuspicion(DateTimeOffset At, IReadOnlyList<string> Reasons);
