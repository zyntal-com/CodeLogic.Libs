using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Guides;

/// <summary>
/// The guides that are running, for all networks and devices. They live here and not on a page, so that a page can be loaded again, or
/// another screen can go on with one: find it with <see cref="Get"/> or <see cref="For"/>.
/// </summary>
public sealed class GuideRuns
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, GuideRun> _runs = [];

    /// <summary>The clock; another one in tests.</summary>
    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>How long a step waits for a person. After that the guide stops.</summary>
    public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromMinutes(15);

    /// <summary>How long a question waits while a stopped guide cleans up.</summary>
    public TimeSpan CleanUpTimeout { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>How long a guide can still be found after its end.</summary>
    public TimeSpan KeepFinished { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>A guide has a new step, or something in it changed.</summary>
    public event Action<GuideRun, GuideStep>? Changed;

    /// <summary>Code of a guide or a listener failed: what it was doing, and how. For the log.</summary>
    public event Action<string, Exception>? Failed;

    /// <summary>Those that are not over yet.</summary>
    public IReadOnlyList<GuideRun> Active { get { lock (_lock) return [.. _runs.Values.Where(r => !r.IsFinished)]; } }

    /// <summary>A run by its ID, or null. Finished ones are there for a while.</summary>
    public GuideRun? Get(string id)
    {
        lock (_lock) return _runs.GetValueOrDefault(id);
    }

    /// <summary>The guide that runs for something, e.g. for the key of a device, or null.</summary>
    public GuideRun? For(string subject) => Active.FirstOrDefault(r => r.Subject == subject);

    /// <summary>
    /// Starts a guide. When the same guide runs for the same subject already, that one is returned: a second screen joins in. Another
    /// guide for the subject is an error.
    /// </summary>
    /// <param name="guide">The guide.</param>
    /// <param name="subject">What it is about, e.g. the key of a device, or null.</param>
    /// <param name="given">Values that need not be asked for.</param>
    public Result<GuideRun> Start(Guide guide, string? subject = null, DeviceArguments? given = null)
    {
        ArgumentNullException.ThrowIfNull(guide);
        GuideRun run;
        lock (_lock)
        {
            var now = Time.GetUtcNow();
            foreach (var old in _runs.Values.Where(r => r.FinishedAt is { } at && now - at > KeepFinished).ToList()) _runs.Remove(old.Id);
            if (subject is not null && _runs.Values.FirstOrDefault(r => !r.IsFinished && r.Subject == subject) is { } other)
            {
                return other.Guide.Name.Equals(guide.Name, StringComparison.OrdinalIgnoreCase) ? other
                    : Error.Conflict(DeviceProtocolsErrors.Busy, $"\"{other.Guide.Label}\" is running already.");
            }
            _runs[(run = new GuideRun(this, guide, subject, given)).Id] = run;
        }
        _ = Task.Run(run.RunAsync);
        return run;
    }

    /// <summary>Stops all of them, e.g. when the application ends, and waits until they cleaned up.</summary>
    /// <param name="timeout">How long to wait.</param>
    public async Task StopAllAsync(TimeSpan timeout)
    {
        var all = Active;
        foreach (var r in all) r.Cancel();
        try { await Task.WhenAll(all.Select(r => r.Completion)).WaitAsync(timeout, Time).ConfigureAwait(false); }
        catch (TimeoutException) { }
    }

    internal void Tell(GuideRun run, GuideStep step)
    {
        foreach (var listener in Changed?.GetInvocationList() ?? [])
        {
            try { ((Action<GuideRun, GuideStep>)listener)(run, step); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { Report($"showing a step of \"{run.Guide.Name}\"", ex); }
        }
    }

    internal void Report(string what, Exception ex) => Failed?.Invoke(what, ex);
}
