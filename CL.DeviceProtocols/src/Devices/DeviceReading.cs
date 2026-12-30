namespace CL.DeviceProtocols;

/// <summary>How far it is known what a device is.</summary>
public enum ReadingState
{
    /// <summary>It was never read completely: it is not known what it is.</summary>
    NotRead,
    /// <summary>It is its turn when the others before it are done.</summary>
    Queued,
    /// <summary>It sleeps, and is read as soon as it wakes up.</summary>
    WaitingToWake,
    /// <summary>It is being read now.</summary>
    Reading,
    /// <summary>Everything is known.</summary>
    Read,
    /// <summary>Reading stopped, see <see cref="DeviceReading.Problem"/>. What was known before still is.</summary>
    Failed,
}

/// <summary>Reading a device: asking it which product it is, what it can do, and how it is set.</summary>
/// <param name="State">How far it is.</param>
/// <param name="Progress">From 0 to 1 while it is read.</param>
/// <param name="Step">What it is asked now, for people, e.g. "Settings"; null when nothing is asked.</param>
/// <param name="Problem">Why it stopped, or null.</param>
public sealed record DeviceReading(ReadingState State, double Progress = 0, string? Step = null, string? Problem = null)
{
    /// <summary>Whether something is still to come.</summary>
    public bool IsRunning => State is ReadingState.Queued or ReadingState.WaitingToWake or ReadingState.Reading;
}
