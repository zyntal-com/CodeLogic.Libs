namespace CL.DeviceProtocols.Protocols.ZWave.Nodes;

/// <summary>Where a stored value came from.</summary>
public enum ValueSource
{
    /// <summary>Loaded from the network cache: the value from the last run, not seen on the network since.</summary>
    Cache,
    /// <summary>The node reported it (an answer to a Get, an unsolicited report, or the interview).</summary>
    Report,
    /// <summary>Read by a background poll.</summary>
    Poll,
    /// <summary>Read by a refresh (on connect, at wake-up or on request).</summary>
    Refresh,
    /// <summary>Stored when a command was sent, before the node reported back.</summary>
    Set,
}

/// <summary>When a stored value was last set, where it came from, and whether the network has confirmed it.</summary>
/// <param name="UpdatedAt">When the value was last stored; <see cref="DateTimeOffset.MinValue"/> when unknown (an old cache).</param>
/// <param name="Source">Where it came from.</param>
/// <param name="Confirmed">
/// True once the node itself reported (or a poll or refresh read) the value in this run. False for values loaded from
/// the cache and for values set by a command that the node has not reported back yet.
/// </param>
public readonly record struct ValueState(DateTimeOffset UpdatedAt, ValueSource Source, bool Confirmed)
{
    /// <summary>The state of a value stored from <paramref name="source"/> at <paramref name="time"/>.</summary>
    public static ValueState From(ValueSource source, DateTimeOffset time) =>
        new(time, source, source is ValueSource.Report or ValueSource.Poll or ValueSource.Refresh);

    /// <summary>How old the value is at <paramref name="now"/>; null when its time is unknown.</summary>
    public TimeSpan? Age(DateTimeOffset now) => UpdatedAt == DateTimeOffset.MinValue ? null : now - UpdatedAt;
}
