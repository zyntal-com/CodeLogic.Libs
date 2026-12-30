using CL.DeviceProtocols.Guides;
using CL.DeviceProtocols.Home;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols;

/// <summary>
/// How a device is set up after it was added. This default works for every device: it asks for a name and a room, asks what the settings
/// are for in plain words, offers the recommended settings, and then tries the device out. A device class overrides the steps that it knows better.
/// </summary>
public class DeviceSetup : DeviceSection
{
    private static readonly TimeSpan TryFor = TimeSpan.FromMinutes(2);

    // One question for each purpose, the same for all brands.
    private static readonly (string Purpose, string Question)[] Questions =
    [
        (SettingPurpose.StateAfterPowerFailure, "What should it do when the power comes back after a power cut?"),
        (SettingPurpose.AutoOff, "Should it turn off by itself after a while?"),
        (SettingPurpose.MotionClearDelay, "How long after the last motion should it say that there is none?"),
        (SettingPurpose.MotionSensitivity, "How easily should it see motion?"),
        (SettingPurpose.MinimumBrightness, "What is the lowest brightness? Raise it when your lamps flicker."),
        (SettingPurpose.Orientation, "Which way is it mounted?"),
    ];

    /// <summary>All steps.</summary>
    /// <param name="g">The guide.</param>
    public virtual async Task RunAsync(GuideContext g)
    {
        ArgumentNullException.ThrowIfNull(g);
        await NameAsync(g).ConfigureAwait(false);
        await SettingsAsync(g).ConfigureAwait(false);
        await RecommendedAsync(g).ConfigureAwait(false);
        await TryOutAsync(g).ConfigureAwait(false);
        g.Done(new GuideText("setup.done", "{device} is ready.", ("device", Device.Name)), Device);
    }

    /// <summary>Asks for a name and a place.</summary>
    protected virtual async Task NameAsync(GuideContext g)
    {
        var objects = Device.Network.Objects;
        var places = new Dictionary<long, string> { [0] = "Nowhere yet" };
        foreach (var o in objects) places[o.Id] = objects.PathOf(o);
        List<FunctionArgument> fields = [new("name", ArgumentKind.Text, "Name") { Default = Device.Name }];
        if (places.Count > 1) fields.Add(new("place", ArgumentKind.Number, "Place") { Options = places, Default = Device.Object?.Id ?? 0, IsOptional = true });
        GuideText? problem = null;
        while (true)
        {
            var values = await g.AskAsync(new GuideText("setup.name", "What do you want to call the {product}, and where is it?", ("product", Device.Info.FullName)), fields, canSkip: true, problem).ConfigureAwait(false);
            if (values is null) return;
            var name = values.Text("name");
            var result = await Device.RenameAsync(name == Device.Info.FullName ? null : name, g.CancellationToken).ConfigureAwait(false);
            if (result.IsSuccess && values.Whole("place") is { } place) result = await Device.MoveAsync(place == 0 ? null : objects.Get(place), g.CancellationToken).ConfigureAwait(false);
            if (result.IsSuccess) return;
            problem = result.Error!.Message;
        }
    }

    /// <summary>Asks about the settings whose purpose is known.</summary>
    protected virtual async Task SettingsAsync(GuideContext g)
    {
        foreach (var (purpose, question) in Questions)
        {
            // Of a device with several outputs only the first one; the others are in its settings.
            if (Device.Settings.For(purpose).FirstOrDefault(s => s is { IsReadOnly: false, IsHidden: false, IsDestructive: false, Recommended: null }) is not { Range: { } range } setting) continue;
            await AskAsync(g, setting, new GuideText($"setting.{purpose}", question), range).ConfigureAwait(false);
        }
    }

    /// <summary>Asks for the value of one setting, and sets it. The person can leave it as it is.</summary>
    /// <param name="g">The guide.</param>
    /// <param name="setting">The setting.</param>
    /// <param name="question">The question in plain words.</param>
    protected static Task AskAsync(GuideContext g, DeviceSetting setting, GuideText question)
    {
        ArgumentNullException.ThrowIfNull(setting);
        return AskAsync(g, setting, question, setting.Range ?? throw new ArgumentException("The setting does not take numbers.", nameof(setting)));
    }

    private static async Task AskAsync(GuideContext g, DeviceSetting setting, GuideText question, (long Min, long Max) range)
    {
        var onlyOptions = setting.OnlyOptions && setting.Options.Count > 0;
        var hints = string.Join(" ", new[] { setting.Description, onlyOptions || setting.Options.Count == 0 ? null : $"{string.Join(", ", setting.Options.Select(o => $"{o.Key} = {o.Value}"))}." }.OfType<string>());
        var field = new FunctionArgument("value", ArgumentKind.Number, setting.Label)
        {
            Description = hints.Length == 0 ? null : hints, Unit = setting.Unit, Default = setting.Value ?? setting.Default,
            Options = onlyOptions ? setting.Options : new Dictionary<long, string>(),
            Min = onlyOptions ? null : Math.Min(range.Min, setting.Options.Keys.DefaultIfEmpty(range.Min).Min()), Max = onlyOptions ? null : Math.Max(range.Max, setting.Options.Keys.DefaultIfEmpty(range.Max).Max()),
        };
        GuideText? problem = null;
        while (true)
        {
            var values = await g.AskAsync(question, [field], canSkip: true, problem).ConfigureAwait(false);
            if (values?.Number("value") is not { } value || Equals(value, setting.Value is IConvertible now and not string ? now.ToDouble(System.Globalization.CultureInfo.InvariantCulture) : null)) return;
            var good = setting.Check(value);
            if (good.IsSuccess)
            {
                await SendAsync(setting.Device, g, ("setup.setting", "Setting it…"), ct => setting.SetAsync(value, ct)).ConfigureAwait(false);
                return;
            }
            problem = good.Error!.Message;
        }
    }

    /// <summary>Offers the recommended settings that are not in place yet.</summary>
    protected virtual async Task RecommendedAsync(GuideContext g)
    {
        var open = Device.Recommended.Where(s => !s.IsAsRecommended).ToList();
        if (open.Count == 0) return;
        if (!await g.OfferAsync(("setup.recommended", "These settings make it work best here. Do you want to use them?"), [.. open.Select(s => new GuideText("", $"{s.Label}: {s.Recommended!.Reason}"))]).ConfigureAwait(false)) return;
        await SendAsync(Device, g, ("setup.recommended.set", "Setting them…"), async ct =>
        {
            var all = await Device.ApplyRecommendedAsync(ct).ConfigureAwait(false);
            return all.FirstOrDefault(r => r.Result.IsFailure) is { } bad ? bad.Result.Error! : Result.Success();
        }).ConfigureAwait(false);
    }

    // To a device that sleeps: it has to wake up first, and the person can leave that for later.
    private static async Task SendAsync(Device device, GuideContext g, GuideText text, Func<CancellationToken, Task<Result>> send)
    {
        await StandardGuides.WakeAsync(device, g).ConfigureAwait(false);
        await g.TryWorkAsync(text, send).ConfigureAwait(false);
    }

    /// <summary>Tries out what the device can do, so that the person sees that it works.</summary>
    protected virtual async Task TryOutAsync(GuideContext g)
    {
        var detected = Device.States.Select(s => s.Name).ToHashSet();
        if (detected.Contains(StateNames.Motion)) await SeeAsync(g, StateNames.Motion, ("try.motion", "Walk past it."), ("try.motion.seen", "It saw you!"), s => s.Flag == true).ConfigureAwait(false);
        if (detected.Contains(StateNames.Door)) await SeeAsync(g, StateNames.Door, ("try.door", "Open the door or window, or close it."), ("try.door.seen", "It noticed!"), _ => true).ConfigureAwait(false);
        if (Device.All<ICodeSlots>().Any(c => c.CanLearn)) await TeachAsync(g).ConfigureAwait(false);
        if (Device.All<IButtons>().Any(b => b.Buttons.Count > 0)) await PressAsync(g).ConfigureAwait(false);
        foreach (var s in Device.All<ISwitch>().Take(1))
        {
            // What hangs on it is not known: ask before it is switched.
            var before = s.IsOn == true;
            await ActAsync(g, ("try.switch", "I will switch it for two seconds. Is it safe to do that now?"), ("try.switch.run", "Switching…"), async ct =>
            {
                var r = before ? await s.TurnOffAsync(ct).ConfigureAwait(false) : await s.TurnOnAsync(ct).ConfigureAwait(false);
                if (r.IsFailure) return r;
                // Back to what it was, also when the guide is stopped meanwhile.
                try { await Task.Delay(TimeSpan.FromSeconds(2), Device.Network.GuideRuns.Time, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { }
                return before ? await s.TurnOnAsync(CancellationToken.None).ConfigureAwait(false) : await s.TurnOffAsync(CancellationToken.None).ConfigureAwait(false);
            }, ("try.switch.ask", "Did it switch?")).ConfigureAwait(false);
        }
        foreach (var c in Device.All<ICover>().Take(1))
            await ActAsync(g, ("try.cover", "I will open it. Is nothing in its way?"), ("try.cover.run", "Opening…"), c.OpenAsync, ("try.cover.ask", "Does it open?")).ConfigureAwait(false);
        foreach (var l in Device.All<ILock>().Take(1))
            await ActAsync(g, ("try.lock", "I will lock it. Leave the door open, so that nobody is locked out."), ("try.lock.run", "Locking…"), l.LockAsync, ("try.lock.ask", "Did the bolt come out?")).ConfigureAwait(false);
        foreach (var s in Device.All<ISiren>().Take(1))
            await ActAsync(g, ("try.siren", "I will play its sound. It can be loud. Is that all right?"), ("try.siren.run", "Playing…"), async ct =>
            {
                var r = await s.PlayAsync(null, ct).ConfigureAwait(false);
                try { await Task.Delay(TimeSpan.FromSeconds(2), Device.Network.GuideRuns.Time, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { }
                var stopped = await s.StopAsync(CancellationToken.None).ConfigureAwait(false);
                return r.IsFailure ? r : stopped;
            }, ("try.siren.ask", "Did you hear it?")).ConfigureAwait(false);
    }

    /// <summary>Waits until the device reports a state, e.g. motion.</summary>
    /// <param name="g">The guide.</param>
    /// <param name="state">The state (<see cref="StateNames"/>).</param>
    /// <param name="what">What the person has to do.</param>
    /// <param name="seen">What to tell when it worked.</param>
    /// <param name="when">Whether a reported state is the right one.</param>
    protected async Task SeeAsync(GuideContext g, string state, GuideText what, GuideText seen, Func<DeviceState, bool> when)
    {
        ArgumentNullException.ThrowIfNull(g);
        ArgumentNullException.ThrowIfNull(when);
        // Listens before the step is shown: a person can be faster than the screen.
        var found = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void On(StateChangedEvent e) { if (e.State.Name == state && when(e.State)) found.TrySetResult(true); }
        Device.StateChanged += On;
        try
        {
            if ((await g.TryWaitForAsync<bool>(what, async ct => await found.Task.WaitAsync(ct).ConfigureAwait(false), TryFor).ConfigureAwait(false)).Done) await g.ShowAsync(seen).ConfigureAwait(false);
        }
        finally { Device.StateChanged -= On; }
    }

    /// <summary>Offers to teach a keypad its tags and codes: without one it is of no use.</summary>
    protected virtual async Task TeachAsync(GuideContext g)
    {
        ArgumentNullException.ThrowIfNull(g);
        var question = Device.All<ICodeSlots>().Any(c => c.Slots.Any(s => s.IsUsed == true))
            ? new GuideText("setup.teach.more", "It knows a tag or code already. Do you want to add another one?") : new GuideText("setup.teach", "Do you want to teach it a tag or a code now?");
        while (Device.Guides.Find("learn") is { } learn && await g.ChooseAsync(question, (true, "Yes"), (false, "No")).ConfigureAwait(false))
        {
            await learn.RunAsync(g).ConfigureAwait(false);
            question = ("setup.teach.next", "It is stored. Do you want to add another one?");
        }
    }

    private async Task PressAsync(GuideContext g)
    {
        // The keys of a keypad only do something together with a tag or code.
        var isKeypad = Device.All<IButtons>().Any(b => b.NeedsCode);
        GuideText what = isKeypad ? new GuideText("try.keypad", "Use it once: press {key}, then show a tag or type a code that it knows.", ("key", string.Join(" or ", Device.All<IButtons>().SelectMany(b => b.Buttons).Select(b => b.Label))))
            : ("try.button", "Press one of its buttons.");
        var used = new TaskCompletionSource<ButtonEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        void On(ButtonEvent e) => used.TrySetResult(e);
        Device.ButtonUsed += On;
        try
        {
            var (done, e) = await g.TryWaitForAsync<ButtonEvent>(what, async ct => await used.Task.WaitAsync(ct).ConfigureAwait(false), TryFor).ConfigureAwait(false);
            if (done) await g.ShowAsync(e!.Slot is { } slot ? new GuideText("try.keypad.seen", "That was \"{button}\", with the tag or code in slot {slot}.", ("button", e.Button.Label), ("slot", slot))
                : new GuideText("try.button.seen", "That was \"{button}\".", ("button", e.Button.Label))).ConfigureAwait(false);
        }
        finally { Device.ButtonUsed -= On; }
    }

    /// <summary>Does something with the device, after the person agreed, and asks whether it worked.</summary>
    /// <param name="g">The guide.</param>
    /// <param name="before">What will happen, and what to look out for.</param>
    /// <param name="text">What to tell meanwhile.</param>
    /// <param name="act">Does it.</param>
    /// <param name="question">Asks whether it worked.</param>
    protected async Task ActAsync(GuideContext g, GuideText before, GuideText text, Func<CancellationToken, Task<Result>> act, GuideText question)
    {
        ArgumentNullException.ThrowIfNull(g);
        while (await g.OfferAsync(before).ConfigureAwait(false))
        {
            await StandardGuides.WakeAsync(Device, g).ConfigureAwait(false);
            if (!await g.TryWorkAsync(text, act).ConfigureAwait(false) || await g.ConfirmAsync(question).ConfigureAwait(false)) return;
            await g.ShowAsync(("try.failed", "The device took the command, but nothing happened. Check what is connected to it, and then try again.")).ConfigureAwait(false);
        }
    }
}
