using System.Text.Json;
using CL.DeviceProtocols.Guides;
using CodeLogic.Core.Events;
using DeviceProtocols.Demo.Rules;

namespace DeviceProtocols.Tests.Common;

/// <summary>The rules of the demo app: when, if, then, else. With made-up devices, so nothing in them can need one protocol.</summary>
public sealed class RuleTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "deviceprotocols-rules-" + Guid.NewGuid().ToString("N"));
    private readonly EventBus _bus = new();
    private readonly Clock _clock = new(new DateTimeOffset(2026, 12, 23, 20, 0, 0, TimeSpan.Zero)); // a Wednesday
    private readonly MadeUpNetwork _network;
    private readonly RuleEngine _engine;
    private readonly MadeUpLink _lamp, _sensor;

    public RuleTests()
    {
        _network = new MadeUpNetwork(new NetworkSetup("Home", _folder) { Events = _bus, GuideRuns = new GuideRuns() });
        _lamp = _network.Add("1", new UnknownDevice());
        _lamp.Can.Add(new MadeUpSwitch(_lamp));
        _sensor = _network.Add("2", new UnknownDevice());
        _sensor.Can.Add(new MadeUpMotion(_sensor));
        _sensor.Can.Add(new Thermometer(_sensor));
        _engine = new RuleEngine(() => _network.Devices, _network.Objects, _bus, _clock);
    }

    public void Dispose()
    {
        _engine.Dispose();
        if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
    }

    // Time that only goes on when a test says so.
    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        private readonly Lock _lock = new();
        private readonly List<Timer> _timers = [];
        private DateTimeOffset _now = now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
        public override DateTimeOffset GetUtcNow() { lock (_lock) return _now; }
        public int Waiting { get { lock (_lock) return _timers.Count; } }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            lock (_lock)
            {
                var t = new Timer(this, () => callback(state), _now + dueTime);
                if (dueTime != Timeout.InfiniteTimeSpan) _timers.Add(t);
                return t;
            }
        }

        public void Go(TimeSpan time)
        {
            List<Timer> due;
            lock (_lock)
            {
                _now += time;
                due = [.. _timers.Where(t => t.At <= _now)];
                _timers.RemoveAll(due.Contains);
            }
            foreach (var t in due) t.Fire();
        }

        private sealed class Timer(Clock clock, Action fire, DateTimeOffset at) : ITimer
        {
            public DateTimeOffset At => at;
            public void Fire() => fire();
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;
            public void Dispose() { lock (clock._lock) clock._timers.Remove(this); }
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }

    private sealed class Thermometer(MadeUpLink link) : ISensor
    {
        public byte Endpoint => 0;
        public IReadOnlyList<Reading> Readings => [new(StateNames.Temperature, "Temperature", link.Values.GetValueOrDefault("temperature") as double?, "°C")];
    }

    private static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value);
    private static DeviceRef Ref(MadeUpLink link) => new(link.Device.Key, link.Device.Name);
    private RuleTrigger When(string state, string op, object? value = null, double? seconds = null) => new() { Device = Ref(_sensor), State = state, Op = op, Value = value is null ? null : Json(value), ForSeconds = seconds };
    private RuleCondition If(string state, string op, object value) => new() { Kind = "state", Device = Ref(_sensor), State = state, Op = op, Value = Json(value) };
    private RuleStep Do(string function) => new() { Device = Ref(_lamp), Function = function };
    private static RuleStep Tell(string text) => new() { Kind = "notify", Text = text };

    private void Set(string value, object? to)
    {
        _sensor.Values[value] = to;
        _network.Tell(_sensor);
    }

    private static async Task Until(Func<bool> when)
    {
        for (var i = 0; i < 500 && !when(); i++) await Task.Delay(10);
        Assert.True(when());
    }

    private async Task<RuleRun> Ended(int count = 1)
    {
        await Until(() => _engine.History.Count == count && _engine.History.All(r => r.Status != "running"));
        return _engine.History[0];
    }

    [Fact]
    public async Task Then_or_else_follows_from_the_question()
    {
        _engine.Use([new Rule { Id = "a", Name = "Light", When = [When("motion", "is", true)], If = If("temperature", "below", 20), Then = [Do("turnOn")], Else = [Do("turnOff"), Tell("Warm: {Home/2.temperature}")] }]);
        List<string> told = [];
        _engine.Notified += (_, t) => told.Add(t);
        Set("temperature", 18.5);
        Assert.Empty(_engine.History); // not a trigger
        Set("motion", true);
        Assert.Equal(("then", "done"), ((await Ended()).Branch, _engine.History[0].Status));
        Assert.Equal(true, _lamp.Values["on0"]);

        Set("motion", false);
        Set("temperature", 22.0);
        Set("motion", true);
        Assert.Equal("else", (await Ended(2)).Branch);
        Assert.Equal(false, _lamp.Values["on0"]);
        Assert.Equal(["Warm: 22 °C"], told);
    }

    [Fact]
    public async Task Above_starts_once_when_it_gets_above()
    {
        _engine.Use([new Rule { Id = "a", Name = "Hot", When = [When("temperature", "above", 25)], Then = [Tell("hot")] }]);
        foreach (var t in new[] { 24.0, 26.0, 27.0, 28.0, 24.0, 26.0 }) Set("temperature", t);
        await Ended(2);
    }

    [Fact]
    public async Task For_a_while_means_without_a_break()
    {
        _engine.Use([new Rule { Id = "a", Name = "Empty room", When = [When("motion", "is", false, 60)], Then = [Tell("nobody")] }]);
        Set("motion", false);
        await Until(() => _clock.Waiting == 1);
        _clock.Go(TimeSpan.FromSeconds(40));
        Set("motion", true);
        await Until(() => _clock.Waiting == 0);
        Set("motion", false);
        await Until(() => _clock.Waiting == 1);
        _clock.Go(TimeSpan.FromSeconds(40));
        await Task.Delay(50);
        Assert.Empty(_engine.History);
        _clock.Go(TimeSpan.FromSeconds(20));
        Assert.Contains("for 1 min", (await Ended()).Reason);
    }

    [Fact]
    public async Task A_new_start_begins_again_or_lets_the_first_one_finish()
    {
        foreach (var restarts in new[] { true, false })
        {
            var before = _engine.History.Count;
            _engine.Use([new Rule { Id = $"r{restarts}", Name = "Light for a while", Restarts = restarts, When = [When("motion", "is", true)], Then = [Do("turnOn"), new() { Kind = "wait", Seconds = 300 }, Do("turnOff")] }]);
            Set("motion", false);
            Set("motion", true);
            await Until(() => _clock.Waiting == 1);
            _clock.Go(TimeSpan.FromSeconds(200));
            Set("motion", false);
            Set("motion", true);
            await Task.Delay(100);
            Assert.Equal(before + (restarts ? 2 : 1), _engine.History.Count);
            _clock.Go(TimeSpan.FromSeconds(150));
            await Task.Delay(100);
            Assert.Equal(restarts, _lamp.Values["on0"]); // 150 s after the second start it is still on; the first one alone is over
            _clock.Go(TimeSpan.FromSeconds(200));
            await Until(() => Equals(_lamp.Values["on0"], false));
            Assert.Equal(restarts ? ["done", "stopped"] : ["done"], _engine.History.Take(restarts ? 2 : 1).Select(r => r.Status));
        }
    }

    [Fact]
    public async Task Questions_can_be_inside_each_other()
    {
        RuleStep inner = new() { Kind = "if", If = If("motion", "is", true), Then = [Tell("b")], Else = [Tell("c"), new() { Kind = "stop" }] };
        var rule = new Rule { Id = "a", Name = "Nested", If = new() { Kind = "any", Items = [If("motion", "is", true), new() { Kind = "none", Items = [If("temperature", "above", 30)] }] }, Then = [Tell("a"), inner, Tell("d")] };
        _engine.Use([rule]);
        List<string> told = [];
        _engine.Notified += (_, t) => told.Add(t);
        Set("temperature", 20.0);
        Set("motion", false);
        _engine.RunNow(rule);
        await Ended();
        Set("motion", true);
        _engine.RunNow(rule);
        await Ended(2);
        Assert.Equal(["a", "c", "a", "b", "d"], told);

        var check = _engine.Check(rule.If!);
        Assert.Equal((true, true), (check.Result, check.Items[0].Result));
        Assert.Equal("Device 2: Motion is seen", check.Items[0].Text);
    }

    [Fact]
    public async Task Clock_and_buttons_start_rules_on_their_days()
    {
        _engine.Use(
        [
            new Rule { Id = "a", Name = "Evening", When = [new() { Kind = "time", At = "20:01", Days = [3] }], Then = [Tell("x")] },
            new Rule { Id = "b", Name = "Weekend", When = [new() { Kind = "time", At = "20:01", Days = [0, 6] }], Then = [Tell("x")] },
            new Rule { Id = "c", Name = "Twice", When = [new() { Kind = "button", Device = Ref(_sensor), Button = 2, Presses = 1 }], If = new() { Kind = "time", From = "20:00", To = "06:00" }, Then = [Tell("x")] },
        ]);
        _engine.Tick();
        _clock.Go(TimeSpan.FromMinutes(1));
        _engine.Tick();
        _engine.Tick();
        Assert.Equal("Evening", (await Ended()).Name);
        _network.Press(_sensor, 1);
        _network.Press(_sensor, 2);
        Assert.Equal(("Twice", "then"), ((await Ended(2)).Name, _engine.History[0].Branch)); // over midnight
    }

    [Fact]
    public async Task A_rule_that_starts_itself_is_turned_off()
    {
        var rule = new Rule { Id = "a", Name = "Loop", When = [new() { Device = Ref(_lamp), State = "on", Op = "changes" }], If = new() { Kind = "state", Device = Ref(_lamp), State = "on", Op = "is", Value = Json(true) }, Then = [Do("turnOff")], Else = [Do("turnOn")] };
        _engine.Use([rule]);
        var tripped = new TaskCompletionSource<Rule>();
        _engine.Tripped += tripped.SetResult;
        _engine.RunNow(rule);
        Assert.Equal("Loop", (await tripped.Task.WaitAsync(TimeSpan.FromSeconds(10))).Name);
        Assert.False(_engine.Rules[0].Enabled);
    }

    [Fact]
    public async Task What_fails_is_told_and_the_rest_goes_on()
    {
        var rule = new Rule { Id = "a", Name = "Partly", Then = [new() { Device = new("Home/99", "Old lamp"), Function = "turnOn" }, Do("fly"), Do("turnOn"), new() { Everything = true, Function = "turnOff" }] };
        _engine.RunNow(rule);
        var run = await Ended();
        Assert.Equal("failed", run.Status);
        Assert.Equal([false, false, true, true], run.Steps.Select(s => s.Ok));
        Assert.Equal("Old lamp: turnOn", run.Steps[0].Text);
        Assert.Equal(false, _lamp.Values["on0"]);
    }

    [Fact]
    public void Mistakes_are_found_before_it_is_saved()
    {
        string[] Errors(Rule r) => [.. _engine.Validate(r).Where(p => p.IsError).Select(p => p.Where)];
        Assert.Empty(_engine.Validate(new Rule { Name = "Fine", When = [When("motion", "is", true)], If = If("temperature", "above", 20), Then = [Do("turnOn")] }));
        Assert.Equal(["name", "then"], Errors(new Rule()));
        Assert.Equal(["when[0]", "when[1]", "if.items[0]", "then[0]", "then[1]", "then[2].if", "then[2].then"], Errors(new Rule
        {
            Name = "Bad", When = [When("temperature", "above", "warm"), new() { Kind = "time", At = "25:00" }], If = new() { Items = [new() { Kind = "days" }] },
            Then = [new(), new() { Kind = "wait" }, new() { Kind = "if" }],
        }));
        var gone = Assert.Single(_engine.Validate(new Rule { Name = "Gone", Then = [new() { Device = new("Home/9", "Old lamp"), Function = "turnOn" }] }));
        Assert.Equal((false, "Old lamp is not there."), (gone.IsError, gone.Message));
    }

    [Fact]
    public async Task Rules_are_kept_and_a_broken_file_is_not_lost()
    {
        var path = Path.Combine(_folder, "rules.json");
        await new RuleStore(path, _engine).ChangeAsync(r => [.. r, new Rule { Id = "a", Name = "Læselampe", When = [When("motion", "is", true)], Then = [Do("turnOn")] }]);
        Assert.Contains("Læselampe", await File.ReadAllTextAsync(path));
        _engine.Use([]);
        Assert.Null(new RuleStore(path, _engine).Load());
        Assert.Equal("Home/2", Assert.Single(_engine.Rules).When[0].Device!.Key);
        await File.WriteAllTextAsync(path, """[{ "id": "a", "name": "A", "then": null }]""");
        Assert.Contains("rules.json.bad", new RuleStore(path, _engine).Load());
        Assert.True(File.Exists(path + ".bad"));
    }
}
