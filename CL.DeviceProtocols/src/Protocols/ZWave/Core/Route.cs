namespace CL.DeviceProtocols.Protocols.ZWave.Core;

/// <summary>The radio protocol a node uses.</summary>
/// <remarks>Ported from zwave-js <c>Protocols</c> (<c>core/src/definitions/Protocol.ts</c>).</remarks>
public enum ZWaveProtocol : byte
{
    /// <summary>Classic Z-Wave (mesh).</summary>
    ZWave = 0,
    /// <summary>Z-Wave Long Range (star).</summary>
    LongRange = 1,
}

/// <summary>Data rate of a route, as the route commands encode it.</summary>
/// <remarks>Ported from zwave-js <c>ZWaveDataRate</c> (<c>core/src/definitions/Protocol.ts</c>).</remarks>
public enum ZWaveDataRate : byte
{
    /// <summary>9.6 kbit/s.</summary>
    Rate9k6 = 0x01,
    /// <summary>40 kbit/s.</summary>
    Rate40k = 0x02,
    /// <summary>100 kbit/s.</summary>
    Rate100k = 0x03,
}

/// <summary>Which kind of route <c>GetPriorityRoute</c> returned.</summary>
/// <remarks>Ported from zwave-js <c>RouteKind</c> (<c>core/src/definitions/Route.ts</c>).</remarks>
public enum RouteKind : byte
{
    /// <summary>No route.</summary>
    None = 0x00,
    /// <summary>Last working route.</summary>
    Lwr = 0x01,
    /// <summary>Next to last working route.</summary>
    Nlwr = 0x02,
    /// <summary>Priority route set by the application.</summary>
    Application = 0x10,
}

/// <summary>Limits of a route.</summary>
/// <remarks>Ported from zwave-js <c>MAX_REPEATERS</c> (<c>core/src/definitions/Route.ts</c>).</remarks>
public static class Routes
{
    /// <summary>How many repeaters a route can hold.</summary>
    public const int MaxRepeaters = 4;

    /// <summary>
    /// Checks a repeater list for the route commands: at most <see cref="MaxRepeaters"/> classic node IDs (1–232).
    /// Throws <see cref="ArgumentException"/> otherwise, because a bad list is a programming error.
    /// </summary>
    /// <param name="repeaters">The repeaters, nearest to the source first.</param>
    /// <param name="paramName">The caller's parameter name for the exception.</param>
    public static byte[] ValidateRepeaters(IEnumerable<ushort> repeaters, string paramName)
    {
        ArgumentNullException.ThrowIfNull(repeaters, paramName);
        var list = repeaters.ToArray();
        if (list.Length > MaxRepeaters || list.Any(id => id is < 1 or > NodeIds.MaxClassic))
            throw new ArgumentException($"A route holds at most {MaxRepeaters} repeaters with node IDs between 1 and {NodeIds.MaxClassic}.", paramName);
        var ret = new byte[MaxRepeaters];
        for (var i = 0; i < list.Length; i++) ret[i] = (byte)list[i];
        return ret;
    }
}
