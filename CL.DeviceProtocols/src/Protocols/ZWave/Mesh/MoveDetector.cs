using CL.DeviceProtocols.Protocols.ZWave.Nodes;

namespace CL.DeviceProtocols.Protocols.ZWave.Mesh;

/// <summary>
/// Decides from the controller's old and new knowledge of a node whether the node was probably moved. Pure functions, so
/// the rules can be tested and tuned without a network.
/// </summary>
public static class MoveDetector
{
    /// <summary>The share of the neighbours (old and new together) that must be the same for the table to count as unchanged.</summary>
    public const double NeighborOverlap = 0.5;

    /// <summary>How many dB the acknowledgement signal must shift, together with a changed route, to count as a move.</summary>
    public const int RssiShiftDb = 20;

    /// <summary>
    /// Compares a node's neighbour tables. Only a table that had neighbours before can show a move: an empty table just means
    /// the controller had not learned them yet. The controller itself is left out, because every node lists it.
    /// </summary>
    /// <param name="previous">The earlier table, or null when it was not known.</param>
    /// <param name="current">The table now.</param>
    /// <param name="controllerId">The controller's node ID.</param>
    /// <returns>The reasons, empty when nothing suggests a move.</returns>
    public static IReadOnlyList<string> FromNeighbors(IReadOnlyList<ushort>? previous, IReadOnlyList<ushort> current, ushort controllerId)
    {
        if (previous is null) return [];
        var before = previous.Where(n => n != controllerId).ToHashSet();
        var now = current.Where(n => n != controllerId).ToHashSet();
        if (before.Count == 0) return [];
        var union = before.Union(now).Count();
        var overlap = (double)before.Intersect(now).Count() / union;
        if (overlap >= NeighborOverlap) return [];
        var gone = before.Except(now).Order().ToList();
        var added = now.Except(before).Order().ToList();
        var parts = new List<string>();
        if (gone.Count > 0) parts.Add($"no longer sees {string.Join(", ", gone)}");
        if (added.Count > 0) parts.Add($"now sees {string.Join(", ", added)}");
        return [$"Its neighbours changed a lot ({string.Join("; ", parts)})."];
    }

    /// <summary>
    /// Compares a node's last working route with the one before. A direct node that now needs repeaters is a strong sign; a
    /// changed route with a big shift in signal strength is too. A changed route alone is normal and is not reported.
    /// </summary>
    /// <param name="previous">The earlier last working route, or null.</param>
    /// <param name="current">The route now.</param>
    /// <param name="controllerStillHears">True when the controller still lists the node as a neighbour. One frame that took a
    /// detour is then normal (a direct attempt failed once), so "direct, now repeated" is not counted.</param>
    /// <returns>The reasons, empty when nothing suggests a move.</returns>
    public static IReadOnlyList<string> FromRoutes(RouteStatistics? previous, RouteStatistics current, bool controllerStillHears = false)
    {
        if (previous is null || previous.SameShape(current)) return [];
        var reasons = new List<string>();
        if (previous.Repeaters.Count == 0 && current.Repeaters.Count > 0 && !controllerStillHears)
            reasons.Add($"It was reached directly and now goes through {string.Join(" → ", current.Repeaters)}.");
        else if (previous.Rssi is { } was && current.Rssi is { } now && Math.Abs(now - was) >= RssiShiftDb)
            reasons.Add($"Its route changed and the signal moved from {was} to {now} dBm.");
        return reasons;
    }
}
