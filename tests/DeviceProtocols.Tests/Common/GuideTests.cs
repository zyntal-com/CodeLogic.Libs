using CL.DeviceProtocols;
using CL.DeviceProtocols.Guides;
using CodeLogic.Core.Results;

namespace DeviceProtocols.Tests.Common;

/// <summary>Guides: the engine, and the ones that every device and network has.</summary>
public sealed class GuideTests : IDisposable
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "deviceprotocols-" + Guid.NewGuid().ToString("N"));
    private readonly GuideRuns _runs = new();

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
    }

    private MadeUpNetwork Network(bool asksForCode = false) => new(new NetworkSetup("Home", _folder) { GuideRuns = _runs, Catalog = () => [MadeUpLamp.Entry] }) { AsksForCode = asksForCode };

    private GuideRun Start(Func<GuideContext, Task> run, DeviceArguments? given = null) => _runs.Start(new Guide("test", "Test", run), null, given).Value!;

    // The next step of a kind, however fast the guide is.
    private static async Task<GuideStep> Until(GuideRun run, Func<GuideStep, bool> when)
    {
        using var limit = new CancellationTokenSource(Soon);
        var step = run.Step;
        while (!when(step))
        {
            Assert.False(run.IsFinished, $"It ended with: {step.Outcome} {step.Text}");
            step = await run.WaitForChangeAsync(step.Revision, limit.Token);
        }
        return step;
    }

    private static Task<GuideStep> Until(GuideRun run, string key) => Until(run, s => s.Text.Key == key);
    private static Task<GuideStep> End(GuideRun run) => run.Completion.WaitAsync(Soon);

    // ── The engine ──────────────────────────────────────────────────────────

    [Fact]
    public async Task Goes_through_every_kind_of_step()
    {
        var pressed = new TaskCompletionSource<string>();
        var run = Start(async g =>
        {
            await g.ShowAsync(("a", "Hello"));
            var values = await g.AskAsync(("b", "How many?"), [new("n", ArgumentKind.Number, "Number") { Min = 1, Max = 3 }]);
            var button = await g.WaitForAsync<string>(("c", "Press"), async ct => await pressed.Task.WaitAsync(ct));
            await g.WorkAsync(("d", "Working"), _ => { g.Report(0.5); return Task.FromResult(Result.Success()); });
            g.Done(new GuideText("e", "{n} times {button}", ("n", values!.Whole("n")), ("button", button)), 7);
        });

        Assert.Equal(GuideStepKind.Show, (await Until(run, "a")).Kind);
        Assert.True(run.Next().IsSuccess);
        Assert.Equal(GuideStepKind.Ask, (await Until(run, "b")).Kind);
        Assert.Equal(DeviceProtocolsErrors.Invalid, run.Answer(new() { ["n"] = 9 }).Error!.Code);
        Assert.Equal("b", run.Step.Text.Key); // a wrong answer changes nothing
        Assert.True(run.Answer(new() { ["n"] = 2 }).IsSuccess);
        Assert.Equal(GuideStepKind.Wait, (await Until(run, "c")).Kind);
        pressed.SetResult("red");

        var end = await End(run);
        Assert.Equal((GuideOutcome.Done, "2 times red", 7), (end.Outcome, end.Text.Text, end.Data));
        Assert.True(run.IsFinished);
        Assert.Same(run, _runs.Get(run.Id));
        Assert.Empty(_runs.Active);
    }

    [Fact]
    public async Task The_first_of_two_screens_counts()
    {
        var run = Start(async g => { await g.ShowAsync(("one", "1")); await g.ShowAsync(("two", "2")); });
        var seen = await Until(run, "one");
        Assert.True(run.Reply(GuideAction.Next, step: seen.Number).IsSuccess);
        Assert.Equal(DeviceProtocolsErrors.StepOver, run.Reply(GuideAction.Next, step: seen.Number).Error!.Code);
        await Until(run, "two");
        Assert.Equal(DeviceProtocolsErrors.StepOver, run.Reply(GuideAction.Next, step: seen.Number).Error!.Code);
        Assert.Equal(DeviceProtocolsErrors.Invalid, run.Retry().Error!.Code); // not offered here
        run.Next();
        await End(run);
    }

    [Fact]
    public async Task What_did_not_work_can_be_tried_again()
    {
        var tries = 0;
        var run = Start(async g => g.Done($"after {await g.WorkAsync<int>(("w", "Working"), _ => Task.FromResult<Result<int>>(++tries < 3 ? Error.Timeout(DeviceProtocolsErrors.Timeout, "No answer.") : tries))}"));
        for (var i = 0; i < 2; i++)
        {
            var step = await Until(run, s => s.Problem is not null);
            Assert.Equal("No answer.", step.Problem!.Text);
            Assert.Equal([GuideAction.Retry, GuideAction.Cancel], step.Actions);
            run.Retry();
            await Until(run, s => s.Number > step.Number);
        }
        Assert.Equal("after 3", (await End(run)).Text.Text);
    }

    [Fact]
    public async Task Waiting_ends_by_itself_and_can_be_skipped()
    {
        var run = Start(async g =>
        {
            var (done, _) = await g.TryWaitForAsync<int>(("w", "Press"), async ct => { await Task.Delay(Timeout.Infinite, ct); return 1; }, TimeSpan.FromMilliseconds(50));
            g.Done(done ? "came" : "skipped");
        });
        var step = await Until(run, s => s.Problem is not null);
        Assert.Equal("guide.timeout", step.Problem!.Key);
        run.Skip();
        Assert.Equal("skipped", (await End(run)).Text.Text);
    }

    [Fact]
    public async Task Stopping_cleans_up_the_last_thing_first()
    {
        List<string> undone = [];
        var run = Start(async g =>
        {
            g.OnCancel(_ => { undone.Add("first"); return Task.CompletedTask; });
            g.OnCancel(async c => { if (await c.ConfirmAsync(("undo", "Take it back?"))) undone.Add("second"); });
            await g.WaitForAsync<int>(("w", "Press"), async ct => { await Task.Delay(Timeout.Infinite, ct); return 1; });
        });
        await Until(run, "w");
        Assert.True(run.Cancel().IsSuccess);
        await Until(run, "undo");
        run.Answer(new() { ["choice"] = 0 });
        Assert.Equal(GuideOutcome.Cancelled, (await End(run)).Outcome);
        Assert.Equal(["second", "first"], undone);
    }

    [Fact]
    public async Task What_is_kept_is_not_cleaned_up()
    {
        var undone = false;
        var run = Start(async g =>
        {
            g.OnCancel(_ => { undone = true; return Task.CompletedTask; });
            g.Keep();
            await g.ShowAsync(("s", "Stop me"));
        });
        await Until(run, "s");
        run.Cancel();
        await End(run);
        Assert.False(undone);
    }

    [Fact]
    public async Task A_question_in_the_middle_of_waiting_stops_the_clock()
    {
        var run = Start(async g => g.Done(await g.WaitForAsync<string>(("w", "Press"), async ct =>
        {
            var code = (await g.AskAsync(("code", "Code?"), [new("code", ArgumentKind.Text, "Code")], cancellationToken: ct))!.Text("code")!;
            await Task.Delay(150, ct); // longer than the time limit
            return code;
        }, TimeSpan.FromMilliseconds(100))));
        await Until(run, "code");
        await Task.Delay(200);
        run.Answer(new() { ["code"] = "12345" });
        Assert.Equal("12345", (await End(run)).Text.Text);
    }

    [Fact]
    public async Task Nobody_answers_forever()
    {
        var runs = new GuideRuns { IdleTimeout = TimeSpan.FromMilliseconds(50) };
        var run = runs.Start(new Guide("test", "Test", g => g.ShowAsync("Anyone?"))).Value!;
        Assert.Equal(GuideOutcome.Cancelled, (await End(run)).Outcome);
    }

    [Fact]
    public async Task Mistakes_in_a_guide_or_a_listener_are_told_and_end_well()
    {
        List<string> failed = [];
        _runs.Failed += (what, _) => { lock (failed) failed.Add(what); };
        var bad = Start(_ => throw new InvalidOperationException("oops"));
        Assert.Equal((GuideOutcome.Failed, DeviceProtocolsErrors.DeviceFailed), ((await End(bad)).Outcome, bad.Step.Error!.Code));

        var run = Start(g => g.ShowAsync(("s", "x")));
        run.Changed += _ => throw new InvalidOperationException("listener");
        await Until(run, "s");
        run.Next();
        Assert.Equal(GuideOutcome.Done, (await End(run)).Outcome);
        Assert.Contains("the guide \"test\"", failed);
    }

    [Fact]
    public async Task Given_values_are_not_asked_for_but_wrong_ones_are()
    {
        FunctionArgument[] fields = [new("n", ArgumentKind.Number, "Number") { Min = 1, Max = 3 }];
        async Task Run(GuideContext g) => g.Done($"{(await g.AskAsync(("q", "?"), fields))!.Whole("n")}");
        Assert.Equal("2", (await End(Start(Run, new() { ["n"] = 2 }))).Text.Text);
        var asked = Start(Run, new() { ["n"] = 8 });
        await Until(asked, "q");
        asked.Answer(new() { ["n"] = 3 });
        Assert.Equal("3", (await End(asked)).Text.Text);
    }

    [Fact]
    public void Texts_can_be_translated_and_steps_are_json()
    {
        var text = new GuideText("hi", "Hello {name}, {name}!", ("name", "{x}"));
        Assert.Equal("Hello {x}, {x}!", text.Text);
        Assert.Equal("Hej {x}", text.Translate(k => k == "hi" ? "Hej {name}" : null));
        Assert.Equal("Hello {x}, {x}!", text.Translate(_ => null));
        var json = new GuideStep
        {
            Number = 3, Kind = GuideStepKind.Ask, Text = text, Actions = [GuideAction.Answer, GuideAction.Cancel],
            Fields = [new("slot", ArgumentKind.Number, "Slot") { Options = new Dictionary<long, string> { [1] = "One" }, Default = 1 }],
        }.ToJson(_ => "Hej");
        Assert.Equal("""{"number":3,"revision":0,"kind":"ask","text":"Hej","key":"hi","actions":["answer","cancel"],"fields":[{"name":"slot","kind":"number","label":"Slot","default":1,"options":[{"value":1,"label":"One"}]}]}""", json.ToJsonString());
    }

    // ── Devices ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task Every_function_has_a_guide()
    {
        var lamp = new MadeUpLamp();
        Network().Add("1", lamp);
        Assert.Equal(["dance", "setup", "read", "check", "blink"], lamp.Guides.Select(g => g.Name));
        var run = lamp.Guides.Start("BLINK").Value!;
        await Until(run, s => s.Kind == GuideStepKind.Ask);
        run.Answer(new() { ["times"] = 3 });
        Assert.Equal("It blinked 3 times.", (await End(run)).Text.Text);
        Assert.Equal(3, lamp.Functions.Blinked);
        Assert.Equal(DeviceProtocolsErrors.GuideNotFound, lamp.Guides.Start("fly").Error!.Code);
    }

    [Fact]
    public async Task A_second_screen_joins_in_and_another_guide_has_to_wait()
    {
        var lamp = new MadeUpLamp();
        Network().Add("1", lamp);
        var first = lamp.Guides.Start("dance").Value!;
        Assert.Same(first, lamp.Guides.Start("dance").Value);
        Assert.Equal(DeviceProtocolsErrors.Busy, lamp.Guides.Start("setup").Error!.Code);
        await Until(first, s => s.Kind == GuideStepKind.Show);
        first.Next();
        await End(first);
        var second = lamp.Guides.Start("setup").Value!;
        Assert.NotSame(first, second);
        second.Cancel();
        await End(second);
    }

    [Fact]
    public async Task A_sleeping_device_is_woken_first()
    {
        var lamp = new MadeUpLamp();
        var link = Network().Add("1", lamp);
        link.Sleeps = true;
        var run = lamp.Guides.Start("blink", new() { ["times"] = 1 }).Value!;
        var step = await Until(run, "wake");
        Assert.Equal("Shake it.", step.Details.Single().Text);
        Assert.Equal(0, lamp.Functions.Blinked);
        link.Woke.SetResult();
        await End(run);
        Assert.Equal(1, lamp.Functions.Blinked);
    }

    [Fact]
    public async Task A_tag_is_learned_into_the_first_free_slot()
    {
        var device = new UnknownDevice();
        var link = Network().Add("1", device);
        var slots = new MadeUpSlots();
        link.Can.Add(slots);
        var run = device.Guides.Start("learn").Value!;
        var step = await Until(run, "learn.slot");
        Assert.Equal(2, step.Fields.Single().Default);
        run.Answer(new() { ["slot"] = 2 });
        await Until(run, "learn.read");
        slots.Shown.SetResult("CAFE");
        Assert.Equal("It is in slot 2 now.", (await End(run)).Text.Text);
        Assert.Equal("CAFE", slots.Stored[2]);
    }

    // ── Setup ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_default_setup_names_asks_recommends_and_tries_out()
    {
        var network = Network();
        var kitchen = (await network.Objects.AddAsync("Kitchen")).Value!;
        var lamp = new MadeUpLamp();
        var link = network.Add("1", lamp);
        var on = new MadeUpSwitch(link);
        link.Can.Add(on);
        link.Can.Add(new MadeUpMotion(link));
        var run = lamp.Guides.Start("setup").Value!;

        await Until(run, "setup.name");
        run.Answer(new() { ["name"] = "Ceiling/lamp", ["place"] = kitchen.Id }); // "/" is not allowed: asked again
        await Until(run, s => s is { Text.Key: "setup.name", Problem: not null });
        run.Answer(new() { ["name"] = "Ceiling lamp", ["place"] = kitchen.Id });

        await Until(run, "setting.state_after_power_failure");
        run.Answer(new() { ["value"] = 1 });
        await Until(run, "setup.recommended");
        run.Next();
        await Until(run, "try.motion");
        link.Values["motion"] = true;
        network.Tell(link);
        await Until(run, "try.motion.seen");
        run.Next();
        await Until(run, "try.switch");
        run.Next();
        await Until(run, "try.switch.ask");
        run.Answer(new() { ["choice"] = 0 });

        Assert.Equal(GuideOutcome.Done, (await End(run)).Outcome);
        Assert.Equal("Kitchen/Ceiling lamp", lamp.Path);
        Assert.Equal([("power", (object)1), ("speed", 5)], link.Written);
        Assert.Equal([true, false], on.Switched); // as it was before
    }

    [Fact]
    public async Task An_unknown_device_that_can_do_nothing_is_only_named()
    {
        var device = new UnknownDevice();
        Network().Add("7", device);
        var run = device.Guides.Start("setup").Value!;
        var step = await Until(run, "setup.name");
        Assert.Single(step.Fields); // there are no places yet
        run.Skip();
        Assert.Equal("Device 7 is ready.", (await End(run)).Text.Text);
    }

    // ── Networks ────────────────────────────────────────────────────────────

    [Fact]
    public async Task Adding_shows_the_instructions_asks_for_the_code_and_sets_up()
    {
        var network = Network(asksForCode: true);
        var lamp = new MadeUpLamp();
        network.Joining.Enqueue(network.Make("4", lamp));
        var run = network.Guides.Start("add", new() { ["product"] = "acme/lamp" }).Value!;
        var step = await Until(run, "add.press");
        Assert.Equal("Press three times.", step.Details.Single().Text);
        Assert.NotNull(step.Until);
        network.ButtonPressed.SetResult();
        await Until(run, "add.code");
        run.Answer(new() { ["code"] = "12345" });
        await Until(run, "setup.name");
        Assert.Equal("12345", network.Code);
        run.Answer(new() { ["name"] = "New lamp" });
        await Until(run, "setting.state_after_power_failure");
        run.Skip();
        await Until(run, "setup.recommended");
        run.Skip();
        var end = await End(run);
        Assert.Equal((GuideOutcome.Done, "New lamp is ready."), (end.Outcome, end.Text.Text));
        Assert.Same(lamp, end.Data);
    }

    [Fact]
    public async Task Stopping_after_it_joined_asks_whether_to_keep_it()
    {
        foreach (var keep in new[] { true, false })
        {
            var network = Network();
            network.Joining.Enqueue(network.Make("4", new MadeUpLamp()));
            var run = network.Guides.Start("add", new() { ["product"] = "acme/lamp" }).Value!;
            await Until(run, "add.press");
            network.ButtonPressed.SetResult();
            await Until(run, "setup.name");
            network.NextToRemove = "4";
            run.Cancel();
            await Until(run, "add.keep");
            run.Answer(new() { ["choice"] = keep ? 0 : 1 });
            Assert.Equal(GuideOutcome.Cancelled, (await End(run)).Outcome);
            Assert.Equal(keep ? [] : ["4"], network.Removed);
        }
    }
}
