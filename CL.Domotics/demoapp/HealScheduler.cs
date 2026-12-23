using System.Text.Json;
using CL.Domotics.Protocols.ZWave.Driver;
using CL.Domotics.Protocols.ZWave.Library;

namespace Domotics.Demo;

/// <summary>When the demo heals the network by itself. The library has no timer: this is the application's.</summary>
/// <param name="Enabled">Whether the schedule runs. Off by default, and it never runs unless the demo was started with --allow-writes.</param>
/// <param name="Time">The local time of day, "HH:mm".</param>
/// <param name="Days">The days of the week it runs on (0 = Sunday).</param>
/// <param name="OnlyFlagged">Heal only the nodes the mesh analysis flags.</param>
/// <param name="IncludeSleeping">Also heal battery nodes, each at its next wake-up.</param>
public sealed record HealSchedule(bool Enabled, string Time, int[] Days, bool OnlyFlagged, bool IncludeSleeping)
{
    /// <summary>Off, 03:00 on every day, flagged nodes only, battery nodes included.</summary>
    public static HealSchedule Default { get; } = new(false, "03:00", [0, 1, 2, 3, 4, 5, 6], true, true);
}

/// <summary>How a node of a run ended.</summary>
/// <param name="NodeId">The node.</param>
/// <param name="Status">Succeeded, Failed, Skipped, NotAwake or Cancelled.</param>
/// <param name="Message">Why, for anything but success.</param>
public sealed record HealNodeRecord(int NodeId, string Status, string? Message);

/// <summary>What the last heal run did.</summary>
/// <param name="Controller">The controller.</param>
/// <param name="Trigger">"schedule" or "manual".</param>
/// <param name="Started">When it began.</param>
/// <param name="Finished">When it ended; null while it runs.</param>
/// <param name="Cancelled">Whether it was cancelled.</param>
/// <param name="Error">Why it could not run, if so.</param>
/// <param name="Nodes">The result per node.</param>
public sealed record HealRunRecord(string Controller, string Trigger, DateTimeOffset Started, DateTimeOffset? Finished, bool Cancelled, string? Error, IReadOnlyList<HealNodeRecord> Nodes);

/// <summary>Runs heals on a timer and on request, keeps the settings and the last run on disk, and tells the page.</summary>
public sealed class HealScheduler(ZWaveLibrary zwave, string folder, bool allowWrites)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly object _gate = new();
    private CancellationTokenSource? _run;
    private HealProgress? _progress;
    private HealRunRecord? _last;
    private HealSchedule _schedule = HealSchedule.Default;
    private DateTime _lastScheduled = DateTime.MinValue;

    /// <summary>Raised when the state changed (a run started, made progress or ended; the schedule changed).</summary>
    public event Action? Changed;

    /// <summary>The current schedule.</summary>
    public HealSchedule Schedule => _schedule;

    /// <summary>The last finished or running run.</summary>
    public HealRunRecord? Last => _last;

    /// <summary>The latest progress of the running heal.</summary>
    public HealProgress? Progress => _progress;

    /// <summary>Whether a run is in progress.</summary>
    public bool Running => _run is not null;

    /// <summary>Loads the saved settings and the last run, and starts the timer.</summary>
    public void Start(CancellationToken stopping)
    {
        _schedule = Read<HealSchedule>("heal-schedule.json") ?? HealSchedule.Default;
        _last = Read<HealRunRecord>("heal-last.json");
        _ = Task.Run(() => LoopAsync(stopping), CancellationToken.None);
    }

    /// <summary>Saves new settings. Turning the schedule on needs --allow-writes, because a heal writes to the network.</summary>
    /// <param name="schedule">The settings.</param>
    /// <returns>An error text, or null.</returns>
    public string? SetSchedule(HealSchedule schedule)
    {
        if (!TimeOnly.TryParseExact(schedule.Time, "HH:mm", out _)) return "The time must look like 03:00.";
        if (schedule.Days.Length == 0 || schedule.Days.Any(d => d is < 0 or > 6)) return "Pick at least one day.";
        if (schedule.Enabled && !allowWrites) return "A heal writes to the network. Start the demo with --allow-writes to turn the schedule on.";
        _schedule = schedule with { Days = [.. schedule.Days.Distinct().Order()] };
        File.WriteAllText(Path.Combine(folder, "heal-schedule.json"), JsonSerializer.Serialize(_schedule, Json));
        Changed?.Invoke();
        return null;
    }

    /// <summary>The next time the schedule runs, or null when it is off.</summary>
    public DateTime? NextRun()
    {
        if (!_schedule.Enabled || !TimeOnly.TryParseExact(_schedule.Time, "HH:mm", out var time)) return null;
        var now = DateTime.Now;
        for (var offset = 0; offset <= 7; offset++)
        {
            var at = now.Date.AddDays(offset).Add(time.ToTimeSpan());
            if (at > now && at > _lastScheduled && _schedule.Days.Contains((int)at.DayOfWeek)) return at;
        }
        return null;
    }

    /// <summary>Starts a heal in the background. Returns an error text, or null when it started.</summary>
    /// <param name="controller">The controller to heal.</param>
    /// <param name="options">What to heal.</param>
    /// <param name="trigger">"manual" or "schedule".</param>
    public string? Start(string controller, HealOptions options, string trigger)
    {
        if (!allowWrites) return "A heal writes to the network. Start the demo with --allow-writes.";
        var c = zwave.Controller(controller);
        if (c.IsFailure || c.Value!.Driver is null) return $"Controller '{controller}' is not connected.";
        CancellationTokenSource cts;
        lock (_gate)
        {
            if (_run is not null) return "A heal is running already.";
            _run = cts = new CancellationTokenSource();
        }
        _ = Task.Run(() => RunAsync(c.Value, options, trigger, cts), CancellationToken.None);
        return null;
    }

    /// <summary>Stops the running heal.</summary>
    public void Cancel()
    {
        lock (_gate) _run?.Cancel();
    }

    private async Task RunAsync(ZWaveController controller, HealOptions options, string trigger, CancellationTokenSource cts)
    {
        var started = DateTimeOffset.Now;
        _progress = null;
        _last = new HealRunRecord(controller.Name, trigger, started, null, false, null, []);
        Changed?.Invoke();
        var progress = new Progress<HealProgress>(p => { _progress = p; Changed?.Invoke(); });
        try
        {
            var r = await controller.HealNetworkAsync(options, progress, cts.Token);
            _last = r.IsFailure
                ? new HealRunRecord(controller.Name, trigger, started, DateTimeOffset.Now, false, r.Error!.Message, [])
                : new HealRunRecord(controller.Name, trigger, started, DateTimeOffset.Now, r.Value!.Cancelled,
                    null, [.. r.Value.Nodes.Select(n => new HealNodeRecord(n.NodeId, n.Status.ToString(), n.Message))]);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _last = new HealRunRecord(controller.Name, trigger, started, DateTimeOffset.Now, false, ex.Message, []);
        }
        finally
        {
            lock (_gate)
            {
                _run = null;
            }
            cts.Dispose();
            File.WriteAllText(Path.Combine(folder, "heal-last.json"), JsonSerializer.Serialize(_last, Json));
            Changed?.Invoke();
        }
    }

    private async Task LoopAsync(CancellationToken stopping)
    {
        try
        {
            while (!stopping.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(20), stopping);
                if (!allowWrites || Running || NextRun() is not { } at || at > DateTime.Now.AddSeconds(20)) continue;
                _lastScheduled = at;
                foreach (var c in zwave.Controllers.Values.Where(c => c.Driver is not null))
                {
                    // One controller at a time: wait for its run before the next starts.
                    var error = Start(c.Name, new HealOptions { OnlyFlagged = _schedule.OnlyFlagged, IncludeSleeping = _schedule.IncludeSleeping }, "schedule");
                    if (error is not null) continue;
                    while (Running && !stopping.IsCancellationRequested) await Task.Delay(TimeSpan.FromSeconds(2), stopping);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Stopping.
        }
    }

    private T? Read<T>(string file) where T : class
    {
        try
        {
            var path = Path.Combine(folder, file);
            return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json) : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            return null;
        }
    }
}
