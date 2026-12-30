using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using CL.DeviceProtocols;
using CL.DeviceProtocols.Home;
using CodeLogic.Core.Events;

namespace DeviceProtocols.Demo.Rules;

/// <summary>
/// Runs the rules. It listens to the events that are the same for every protocol, so a rule can turn on a Zigbee lamp when a Z-Wave sensor sees motion.
/// </summary>
public sealed partial class RuleEngine : IDisposable
{
    private const int MaxDepth = 8;
    private const int MaxRunsInTenSeconds = 20;

    private readonly Func<IReadOnlyList<Device>> _devices;
    private readonly HomeObjects _objects;
    private readonly TimeProvider _time;
    private readonly IEventSubscription[] _subscriptions;
    private readonly Lock _lock = new();
    private readonly ConcurrentDictionary<string, Active> _active = new();
    private readonly Dictionary<(string Rule, int Trigger), CancellationTokenSource> _holding = [];
    private readonly Dictionary<string, Queue<DateTimeOffset>> _starts = [];
    private readonly LinkedList<RuleRun> _history = [];
    private volatile IReadOnlyList<Rule> _rules = [];
    private DateTime _minute;

    private sealed record Active(CancellationTokenSource Stop, RuleRun Run);

    public RuleEngine(Func<IReadOnlyList<Device>> devices, HomeObjects objects, IEventBus events, TimeProvider? time = null)
    {
        (_devices, _objects, _time) = (devices, objects, time ?? TimeProvider.System);
        _minute = Minute(Now);
        _subscriptions =
        [
            events.Subscribe<StateChangedEvent>(OnState),
            events.Subscribe<ButtonEvent>(OnButton),
            events.Subscribe<DeviceOnlineEvent>(OnOnline),
        ];
    }

    /// <summary>A run began, went on or ended.</summary>
    public event Action<RuleRun>? Changed;

    /// <summary>A rule wants to tell something.</summary>
    public event Action<Rule, string>? Notified;

    /// <summary>A rule was turned off because it started itself again and again.</summary>
    public event Action<Rule>? Tripped;

    public IReadOnlyList<Rule> Rules => _rules;

    /// <summary>The last runs, the newest first.</summary>
    public IReadOnlyList<RuleRun> History { get { lock (_lock) return [.. _history]; } }

    private DateTime Now => TimeZoneInfo.ConvertTime(_time.GetUtcNow(), _time.LocalTimeZone).DateTime;
    private static DateTime Minute(DateTime t) => new(t.Year, t.Month, t.Day, t.Hour, t.Minute, 0);

    /// <summary>Uses these rules from now on. Rules that run go on, except when they are gone or off.</summary>
    public void Use(IReadOnlyList<Rule> rules)
    {
        lock (_lock)
        {
            // What was waited for belongs to the rules as they were.
            foreach (var h in _holding.Values) h.Cancel();
            _holding.Clear();
            _starts.Clear();
            _rules = rules;
        }
        foreach (var (id, a) in _active) if (rules.FirstOrDefault(r => r.Id == id) is not { Enabled: true }) a.Stop.Cancel();
    }

    /// <summary>Follows the clock until it is stopped.</summary>
    public async Task RunClockAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(60 - Now.Second), _time, cancellationToken);
                Tick();
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Starts what is due since the last time.</summary>
    internal void Tick()
    {
        var now = Minute(Now);
        // After a sleep of the computer only what is due now: not everything of the night at once.
        if (now == _minute) return;
        _minute = now;
        foreach (var (rule, t, _) in Triggers("time"))
            if (TimeOnly.TryParse(t.At, CultureInfo.InvariantCulture, out var at) && at.Hour == now.Hour && at.Minute == now.Minute && IsDay(t.Days, now)) Start(rule, $"It is {t.At}.");
    }

    private static bool IsDay(List<int> days, DateTime at) => days.Count == 0 || days.Contains((int)at.DayOfWeek);

    private IEnumerable<(Rule Rule, RuleTrigger Trigger, int Index)> Triggers(string kind) =>
        _rules.Where(r => r.Enabled).SelectMany(r => r.When.Select((t, i) => (r, t, i)).Where(x => x.t.Kind == kind));

    // ── What starts a rule ──────────────────────────────────────────────────

    private void OnState(StateChangedEvent e)
    {
        foreach (var (rule, t, i) in Triggers("state"))
        {
            if (t.Device?.Key != e.Device.Key || t.State != e.State.Name || t.Endpoint != e.State.Endpoint) continue;
            var now = t.Op == "changes" || Compare(t.Op, e.State.Value, t.Value);
            // "above 25" starts when it gets above, and not with every number that still is.
            var before = t.Op != "changes" && e.Previous is not null && Compare(t.Op, e.Previous, t.Value);
            var reason = $"{Words.Say(e.Device.Name, e.State)}.";
            if (t.ForSeconds is not > 0)
            {
                if (now && !before) Start(rule, reason);
                continue;
            }
            Hold(rule, i, t, now, reason);
        }
    }

    // It must stay like that for a while: the clock runs from the first time, and stops when it is over.
    private void Hold(Rule rule, int index, RuleTrigger t, bool isSo, string reason)
    {
        lock (_lock)
        {
            var key = (rule.Id, index);
            if (!isSo || t.Op == "changes")
            {
                if (_holding.Remove(key, out var over)) over.Cancel();
                if (!isSo) return;
            }
            if (_holding.ContainsKey(key)) return;
            var stop = _holding[key] = new CancellationTokenSource();
            _ = Task.Run(async () =>
            {
                try { await Task.Delay(TimeSpan.FromSeconds(t.ForSeconds!.Value), _time, stop.Token); }
                catch (OperationCanceledException) { return; }
                // It stays in the list, so that it does not start again before it was different.
                Start(rule, $"{reason[..^1]} for {Span(t.ForSeconds!.Value)}.");
            });
        }
    }

    private void OnButton(ButtonEvent e)
    {
        foreach (var (rule, t, _) in Triggers("button"))
        {
            if (t.Device?.Key != e.Device.Key || (t.Button is { } n && n != e.Button.Number) || (t.Slot is { } slot && slot != e.Slot) || !e.Action.ToString().Equals(t.Action, StringComparison.OrdinalIgnoreCase)) continue;
            if (e.Action == ButtonAction.Pressed && e.Presses != Math.Max(t.Presses, 1)) continue;
            Start(rule, $"{e.Device.Name}: {e.Button.Label} was {(e.Action == ButtonAction.Pressed && e.Presses > 1 ? $"pressed {e.Presses} times" : e.Action.ToString().ToLowerInvariant())}{(e.Slot is { } used ? $" with the tag or code in slot {used}" : "")}.");
        }
    }

    private void OnOnline(DeviceOnlineEvent e)
    {
        foreach (var (rule, t, _) in Triggers("online"))
            if (t.Device?.Key == e.Device.Key && t.Online == e.IsOnline) Start(rule, $"{e.Device.Name} {(e.IsOnline ? "answers again" : "does not answer any more")}.");
    }

    // ── Running ─────────────────────────────────────────────────────────────

    /// <summary>Runs a rule by hand.</summary>
    /// <param name="rule">The rule; it need not be saved.</param>
    /// <param name="branch">"then" or "else" to leave out the question, or null to ask it.</param>
    public RuleRun RunNow(Rule rule, string? branch = null) => Begin(rule, "Started by hand.", branch);

    /// <summary>Stops a rule that runs.</summary>
    public bool Stop(string ruleId)
    {
        if (!_active.TryGetValue(ruleId, out var a)) return false;
        a.Stop.Cancel();
        return true;
    }

    private void Start(Rule rule, string reason)
    {
        // The rule may have been changed while something was waited for.
        if (_rules.FirstOrDefault(r => r.Id == rule.Id) is not { Enabled: true } current) return;
        lock (_lock)
        {
            var now = _time.GetUtcNow();
            if (!_starts.TryGetValue(rule.Id, out var starts)) _starts[rule.Id] = starts = new Queue<DateTimeOffset>();
            while (starts.TryPeek(out var first) && now - first > TimeSpan.FromSeconds(10)) starts.Dequeue();
            starts.Enqueue(now);
            if (starts.Count > MaxRunsInTenSeconds)
            {
                _rules = [.. _rules.Select(r => r.Id == rule.Id ? r with { Enabled = false } : r)];
                starts.Clear();
                current = null;
            }
        }
        if (current is null)
        {
            Stop(rule.Id);
            Tripped?.Invoke(rule);
            return;
        }
        if (!current.Restarts && _active.ContainsKey(rule.Id)) return;
        Begin(current, reason, null);
    }

    private RuleRun Begin(Rule rule, string reason, string? branch)
    {
        var run = new RuleRun { RuleId = rule.Id, Name = rule.Name, At = _time.GetUtcNow(), Reason = reason };
        var mine = new Active(new CancellationTokenSource(), run);
        if (rule.Id.Length > 0)
        {
            Active? earlier = null;
            _active.AddOrUpdate(rule.Id, mine, (_, old) => { earlier = old; return mine; });
            earlier?.Stop.Cancel();
        }
        lock (_lock)
        {
            _history.AddFirst(run);
            while (_history.Count > 100) _history.RemoveLast();
        }
        _ = Task.Run(async () =>
        {
            try
            {
                run.Branch = branch ?? (rule.If is null || Check(rule.If).Result ? "then" : "else");
                Tell(run);
                await DoAsync(rule, run.Branch == "then" ? rule.Then : rule.Else, run, 0, mine.Stop.Token);
                run.Status = run.Steps.Any(s => !s.Ok) ? "failed" : "done";
            }
            catch (OperationCanceledException) { run.Status = "stopped"; }
            catch (StopRuleException) { run.Status = "done"; }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Add(run, "The rule failed.", false, ex.Message);
                run.Status = "failed";
            }
            finally { _active.TryRemove(KeyValuePair.Create(rule.Id, mine)); }
            Tell(run);
        });
        return run;
    }

    private sealed class StopRuleException : Exception;

    private void Add(RuleRun run, string text, bool ok, string? message)
    {
        lock (run.Steps) run.Steps.Add(new RuleRunStep(text, ok, message));
        Tell(run);
    }

    private void Tell(RuleRun run) => Changed?.Invoke(run);

    // A step that fails does not keep the next ones from running: one lamp without power must not leave the door open.
    private async Task DoAsync(Rule rule, List<RuleStep> steps, RuleRun run, int depth, CancellationToken ct)
    {
        if (depth > MaxDepth) throw new InvalidOperationException($"More than {MaxDepth} levels.");
        foreach (var s in steps)
        {
            ct.ThrowIfCancellationRequested();
            switch (s.Kind)
            {
                case "run":
                    await FunctionAsync(s, run, ct);
                    break;
                case "wait":
                    Add(run, $"Wait {Span(s.Seconds)}", true, null);
                    await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(s.Seconds, 0, 86_400)), _time, ct);
                    break;
                case "notify":
                    var text = Fill(s.Text ?? "");
                    Add(run, $"Tell: {text}", true, null);
                    Notified?.Invoke(rule, text);
                    break;
                case "if":
                    var isSo = s.If is null || Check(s.If).Result;
                    Add(run, isSo ? "It is so: then" : "It is not so: else", true, null);
                    await DoAsync(rule, isSo ? s.Then : s.Else, run, depth + 1, ct);
                    break;
                case "stop":
                    Add(run, "Stop", true, null);
                    throw new StopRuleException();
                default:
                    Add(run, $"Unknown step \"{s.Kind}\"", false, null);
                    break;
            }
        }
    }

    private async Task FunctionAsync(RuleStep s, RuleRun run, CancellationToken ct)
    {
        var arguments = new DeviceArguments();
        foreach (var (name, value) in s.Arguments) arguments[name] = Plain(value);
        if (s.Device is { } reference)
        {
            if (Find(reference.Key) is not { } device)
            {
                Add(run, $"{reference.Name ?? reference.Key}: {s.Function}", false, "The device is not there.");
                return;
            }
            var r = await device.RunAsync(s.Function ?? "", arguments, cancellationToken: ct);
            Add(run, $"{device.Name}: {device.Functions.Find(s.Function ?? "")?.Label ?? s.Function}", r.IsSuccess, r.IsSuccess ? r.Value!.Message : r.Error!.Message);
            return;
        }
        var place = s.Object is { } id ? _objects.Get(id) : null;
        if (s.Object is not null && place is null) { Add(run, $"{s.Function}", false, "The room is not there."); return; }
        var within = place is null ? null : _objects.Within(place).Select(o => o.Id).ToHashSet();
        var devices = _devices().Where(d => within is null || (d.Object is { } o && within.Contains(o.Id))).ToList();
        var results = devices.Count == 0 ? [] : await devices[0].Network.RunForAllAsync(devices, s.Function ?? "", arguments, ct);
        var bad = results.Where(r => r.Result.IsFailure).ToList();
        Add(run, $"{(place is null ? "Everything" : $"All in {place.Name}")}: {s.Function}", bad.Count == 0,
            bad.Count == 0 ? $"{results.Count} done." : string.Join(" ", bad.Select(b => $"{b.Device.Name}: {b.Result.Error!.Message}")));
    }

    // ── Conditions ──────────────────────────────────────────────────────────

    /// <summary>Whether a condition is so now, and why.</summary>
    public RuleCheck Check(RuleCondition c, int depth = 0)
    {
        if (depth > MaxDepth) return new RuleCheck($"More than {MaxDepth} levels", false, []);
        switch (c.Kind)
        {
            case "all" or "any" or "none":
                var items = c.Items.Select(i => Check(i, depth + 1)).ToList();
                return c.Kind switch
                {
                    "all" => new RuleCheck("All of these", items.All(i => i.Result), items),
                    "any" => new RuleCheck("Any of these", items.Any(i => i.Result), items),
                    _ => new RuleCheck("None of these", !items.Any(i => i.Result), items),
                };
            case "state":
                if (c.Device is null || Find(c.Device.Key) is not { } device) return new RuleCheck($"{c.Device?.Name ?? "The device"} is not there", false, []);
                if (device.State(c.State ?? "", c.Endpoint) is not { } state) return new RuleCheck($"{device.Name} has no {c.State}", false, []);
                if (state.Value is null) return new RuleCheck($"{device.Name}: {state.Label} is not known yet", false, []);
                return new RuleCheck(Words.Say(device.Name, state), Compare(c.Op, state.Value, c.Value), []);
            case "online":
                if (c.Device is null || Find(c.Device.Key) is not { } d) return new RuleCheck($"{c.Device?.Name ?? "The device"} is not there", false, []);
                return new RuleCheck($"{d.Name} {(d.IsOnline ? "answers" : "does not answer")}", d.IsOnline == c.Online, []);
            case "time":
                var now = TimeOnly.FromDateTime(Now);
                if (!TimeOnly.TryParse(c.From, CultureInfo.InvariantCulture, out var from) || !TimeOnly.TryParse(c.To, CultureInfo.InvariantCulture, out var to)) return new RuleCheck("The time is missing", false, []);
                // 22:00 to 06:00 goes over midnight.
                return new RuleCheck($"It is {now:HH\\:mm}", from <= to ? now >= from && now < to : now >= from || now < to, []);
            case "days":
                return new RuleCheck($"It is {Now.DayOfWeek}", IsDay(c.Days, Now), []);
            default:
                return new RuleCheck($"Unknown condition \"{c.Kind}\"", false, []);
        }
    }

    private Device? Find(string key) => _devices().FirstOrDefault(d => d.Key == key);

    internal static bool Compare(string op, object? actual, JsonElement? wanted)
    {
        if (actual is null || wanted is not { } w) return false;
        var plain = Plain(w);
        if (op is "above" or "below") return Number(actual) is { } a && Number(plain) is { } b && (op == "above" ? a > b : a < b);
        var same = Number(actual) is { } x && Number(plain) is { } y ? Math.Abs(x - y) < 1e-9
            : actual is bool flag ? plain is bool other ? flag == other : flag.ToString().Equals($"{plain}", StringComparison.OrdinalIgnoreCase)
            : $"{actual}".Equals($"{plain}", StringComparison.OrdinalIgnoreCase);
        return op == "isNot" ? !same : op == "is" && same;
    }

    private static double? Number(object? value) => value switch
    {
        null or bool => null,
        string s => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null,
        IConvertible c => c.ToDouble(CultureInfo.InvariantCulture),
        _ => null,
    };

    private static object? Plain(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Number => e.GetDouble(),
        JsonValueKind.String => e.GetString(),
        _ => null,
    };

    private static string Span(double seconds) => seconds switch
    {
        >= 3600 when seconds % 3600 == 0 => $"{seconds / 3600:0} h",
        >= 60 when seconds % 60 == 0 => $"{seconds / 60:0} min",
        _ => string.Create(CultureInfo.InvariantCulture, $"{seconds:0.#} s"),
    };

    [GeneratedRegex(@"\{([^{}]+)\.(\w+)\}")] private static partial Regex Placeholder();

    private string Fill(string text) => Placeholder().Replace(text, m => Find(m.Groups[1].Value)?.State(m.Groups[2].Value) is { } s ? Words.Of(s) : m.Value);

    // ── What cannot work ────────────────────────────────────────────────────

    /// <summary>What is wrong with a rule. A device that is not there now is only a warning.</summary>
    public IReadOnlyList<RuleProblem> Validate(Rule rule)
    {
        var problems = new List<RuleProblem>();
        void Error(string where, string message) => problems.Add(new(where, message, true));
        void Warn(string where, string message) => problems.Add(new(where, message, false));
        if (string.IsNullOrWhiteSpace(rule.Name)) Error("name", "Give the rule a name.");
        if (rule.Name.Length > 100) Error("name", "The name is too long.");
        for (var i = 0; i < rule.When.Count; i++)
        {
            var (t, at) = (rule.When[i], $"when[{i}]");
            if (t.Kind == "time")
            {
                if (!TimeOnly.TryParse(t.At, CultureInfo.InvariantCulture, out _)) Error(at, "Choose a time.");
                continue;
            }
            if (t.Device is null) { Error(at, "Choose a device."); continue; }
            var device = Find(t.Device.Key);
            if (device is null) Warn(at, $"{t.Device.Name ?? t.Device.Key} is not there.");
            if (t.Kind == "state") State(at, device, t.State, t.Endpoint, t.Op, t.Value, true);
            else if (t.Kind is not ("button" or "online")) Error(at, "This trigger is not known.");
        }
        if (rule.If is { } c) Condition(c, "if", 0);
        if (rule.Then.Count + rule.Else.Count == 0) Error("then", "Add something to do.");
        Steps(rule.Then, "then", 0);
        Steps(rule.Else, "else", 0);
        return problems;

        void State(string at, Device? device, string? name, byte endpoint, string op, JsonElement? value, bool isTrigger)
        {
            if (string.IsNullOrEmpty(name)) { Error(at, "Choose what to look at."); return; }
            if (op is not ("is" or "isNot" or "above" or "below") && !(isTrigger && op == "changes")) Error(at, "Choose how to compare.");
            else if (op != "changes" && (value is null || Plain(value.Value) is null or "")) Error(at, "Fill in a value.");
            else if (op is "above" or "below" && Number(Plain(value!.Value)) is null) Error(at, "Fill in a number.");
            if (device is not null && device.State(name, endpoint) is null) Warn(at, $"{device.Name} has no {name}.");
        }

        void Condition(RuleCondition x, string at, int depth)
        {
            if (depth > MaxDepth) { Error(at, $"More than {MaxDepth} levels."); return; }
            switch (x.Kind)
            {
                case "all" or "any" or "none":
                    if (x.Items.Count == 0 && depth > 0) Error(at, "This group is empty.");
                    for (var i = 0; i < x.Items.Count; i++) Condition(x.Items[i], $"{at}.items[{i}]", depth + 1);
                    break;
                case "state" or "online":
                    if (x.Device is null) { Error(at, "Choose a device."); break; }
                    var device = Find(x.Device.Key);
                    if (device is null) Warn(at, $"{x.Device.Name ?? x.Device.Key} is not there.");
                    if (x.Kind == "state") State(at, device, x.State, x.Endpoint, x.Op, x.Value, false);
                    break;
                case "time":
                    if (!TimeOnly.TryParse(x.From, CultureInfo.InvariantCulture, out _) || !TimeOnly.TryParse(x.To, CultureInfo.InvariantCulture, out _)) Error(at, "Choose from when to when.");
                    break;
                case "days":
                    if (x.Days.Count == 0) Error(at, "Choose a day.");
                    break;
                default: Error(at, "This condition is not known."); break;
            }
        }

        void Steps(List<RuleStep> steps, string path, int depth)
        {
            if (depth > MaxDepth) { Error(path, $"More than {MaxDepth} levels."); return; }
            for (var i = 0; i < steps.Count; i++)
            {
                var (s, at) = (steps[i], $"{path}[{i}]");
                switch (s.Kind)
                {
                    case "run":
                        if (s.Device is null && s.Object is null && !s.Everything) { Error(at, "Choose a device or a room."); break; }
                        if (string.IsNullOrEmpty(s.Function)) { Error(at, "Choose what to do."); break; }
                        if (s.Object is { } id && _objects.Get(id) is null) Warn(at, "The room is not there.");
                        if (s.Device is null) break;
                        if (Find(s.Device.Key) is not { } device) { Warn(at, $"{s.Device.Name ?? s.Device.Key} is not there."); break; }
                        if (device.Functions.Find(s.Function) is not { } function) { Warn(at, $"{device.Name} cannot do that."); break; }
                        var arguments = new DeviceArguments();
                        foreach (var (name, value) in s.Arguments) arguments[name] = Plain(value);
                        if (arguments.Check(function.Arguments) is { } wrong) Error(at, wrong.Message);
                        break;
                    case "wait":
                        if (s.Seconds is not (> 0 and <= 86_400)) Error(at, "Wait between a moment and a day.");
                        break;
                    case "notify":
                        if (string.IsNullOrWhiteSpace(s.Text)) Error(at, "Fill in what to tell.");
                        break;
                    case "if":
                        if (s.If is null || (s.If.Kind is "all" or "any" or "none" && s.If.Items.Count == 0)) Error($"{at}.if", "Add what to check.");
                        else Condition(s.If, $"{at}.if", 0);
                        if (s.Then.Count + s.Else.Count == 0) Error($"{at}.then", "Add something to do.");
                        Steps(s.Then, $"{at}.then", depth + 1);
                        Steps(s.Else, $"{at}.else", depth + 1);
                        break;
                    case "stop": break;
                    default: Error(at, "This step is not known."); break;
                }
            }
        }
    }

    public void Dispose()
    {
        foreach (var s in _subscriptions) s.Dispose();
        lock (_lock) foreach (var h in _holding.Values) h.Cancel();
        foreach (var a in _active.Values) a.Stop.Cancel();
    }
}
