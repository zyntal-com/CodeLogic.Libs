using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Guides;

/// <summary>
/// What a guide works with: it shows steps and gets the answers. When the guide is stopped, whatever waits here ends with an
/// <see cref="OperationCanceledException"/>; a guide need not catch it.
/// </summary>
public sealed class GuideContext
{
    private readonly GuideRun _run;
    private readonly GuideRuns _owner;
    private readonly DeviceArguments _given;
    private readonly Stack<Func<GuideContext, Task>> _cleanUp = new();
    private Action? _stopTimer;

    internal GuideContext(GuideRun run, GuideRuns owner, DeviceArguments given)
    {
        (_run, _owner, _given) = (run, owner, []);
        foreach (var (k, v) in given) _given[k] = v; // a copy: it is used up
    }

    internal GuideText? DoneText { get; private set; }
    internal object? DoneData { get; private set; }

    /// <summary>Ends when someone stops the guide.</summary>
    public CancellationToken CancellationToken => _run.Token;

    // ── Showing and asking ──────────────────────────────────────────────────

    /// <summary>Shows something, and waits until the person goes on.</summary>
    /// <param name="text">What to tell.</param>
    /// <param name="details">More about it.</param>
    public Task ShowAsync(GuideText text, params IReadOnlyList<GuideText> details) =>
        PresentAsync(new GuideStep { Kind = GuideStepKind.Show, Text = text, Details = details, Actions = [GuideAction.Next, GuideAction.Cancel] });

    /// <summary>Shows something that can be left out.</summary>
    /// <returns>False when the person skipped it.</returns>
    public async Task<bool> OfferAsync(GuideText text, params IReadOnlyList<GuideText> details) =>
        (await PresentAsync(new GuideStep { Kind = GuideStepKind.Show, Text = text, Details = details, Actions = [GuideAction.Next, GuideAction.Skip, GuideAction.Cancel] }).ConfigureAwait(false)).Action == GuideAction.Next;

    /// <summary>
    /// Asks for values. Those that were given when the guide was started are not asked for; when all were given, no step is shown.
    /// </summary>
    /// <param name="text">What to tell.</param>
    /// <param name="fields">What to fill in.</param>
    /// <param name="canSkip">Whether the person can go on without it.</param>
    /// <param name="problem">What was wrong with the answer before, or null.</param>
    /// <param name="cancellationToken">Takes the question back, e.g. because the device gave up.</param>
    /// <returns>The values, or null when it was skipped.</returns>
    public async Task<DeviceArguments?> AskAsync(GuideText text, IReadOnlyList<FunctionArgument> fields, bool canSkip = false, GuideText? problem = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fields);
        // Each given value counts once: when it turns out to be wrong, the person is asked.
        var values = new DeviceArguments();
        foreach (var f in fields)
        {
            if (_given.Remove(f.Name, out var v) && new DeviceArguments { [f.Name] = v }.Check([f]) is null) values[f.Name] = v;
        }
        var open = fields.Where(f => !values.ContainsKey(f.Name)).ToList();
        if (open.Count == 0 || (values.Count > 0 && open.All(f => f.IsOptional))) return values;
        var reply = await PresentAsync(new GuideStep
        {
            Kind = GuideStepKind.Ask, Text = text, Fields = open, Problem = problem,
            Actions = canSkip ? [GuideAction.Answer, GuideAction.Skip, GuideAction.Cancel] : [GuideAction.Answer, GuideAction.Cancel],
        }, cancellationToken).ConfigureAwait(false);
        if (reply.Action == GuideAction.Skip) return null;
        foreach (var (k, v) in reply.Values) values[k] = v;
        return values;
    }

    /// <summary>Asks for one of several things.</summary>
    /// <param name="text">The question.</param>
    /// <param name="choices">The choices with their names.</param>
    /// <returns>The chosen one.</returns>
    public async Task<T> ChooseAsync<T>(GuideText text, params IReadOnlyList<(T Value, string Label)> choices)
    {
        ArgumentNullException.ThrowIfNull(choices);
        var field = new FunctionArgument("choice", ArgumentKind.Number, text?.Text ?? "") { Options = choices.Select((c, i) => (c.Label, i)).ToDictionary(c => (long)c.i, c => c.Label) };
        var values = await AskAsync(text!, [field]).ConfigureAwait(false);
        return choices[values!.Whole("choice")!.Value].Value;
    }

    /// <summary>Asks a question with yes or no.</summary>
    public Task<bool> ConfirmAsync(GuideText text) => ChooseAsync(text, (true, "Yes"), (false, "No"));

    // ── Waiting and working ─────────────────────────────────────────────────

    /// <summary>
    /// Waits for something that a person does. When it does not work or takes too long, the person can try again or stop.
    /// </summary>
    /// <param name="text">What to do.</param>
    /// <param name="wait">Waits for it, and returns what came.</param>
    /// <param name="timeout">How long to wait, or null for no limit. Time spent on questions in between does not count.</param>
    /// <param name="details">More about it.</param>
    public async Task<T> WaitForAsync<T>(GuideText text, Func<CancellationToken, Task<Result<T>>> wait, TimeSpan? timeout = null, params IReadOnlyList<GuideText> details) =>
        (await RunAsync(GuideStepKind.Wait, text, wait, timeout, false, details).ConfigureAwait(false)).Value!;

    /// <summary>Waits for something that a person does.</summary>
    public Task WaitForAsync(GuideText text, Func<CancellationToken, Task<Result>> wait, TimeSpan? timeout = null, params IReadOnlyList<GuideText> details) =>
        WaitForAsync(text, WithValue(wait), timeout, details);

    /// <summary>Like <see cref="WaitForAsync{T}"/>, but the person can go on without it.</summary>
    /// <returns>Whether it came, and what.</returns>
    public Task<(bool Done, T? Value)> TryWaitForAsync<T>(GuideText text, Func<CancellationToken, Task<Result<T>>> wait, TimeSpan? timeout = null, params IReadOnlyList<GuideText> details) =>
        RunAsync(GuideStepKind.Wait, text, wait, timeout, true, details);

    /// <summary>Does something that takes a moment. When it does not work, the person can try again or stop.</summary>
    /// <param name="text">What happens.</param>
    /// <param name="work">Does it.</param>
    public async Task<T> WorkAsync<T>(GuideText text, Func<CancellationToken, Task<Result<T>>> work) =>
        (await RunAsync(GuideStepKind.Work, text, work, null, false, []).ConfigureAwait(false)).Value!;

    /// <summary>Does something that takes a moment.</summary>
    public Task WorkAsync(GuideText text, Func<CancellationToken, Task<Result>> work) => WorkAsync(text, WithValue(work));

    /// <summary>Like <see cref="WorkAsync(GuideText, Func{CancellationToken, Task{Result}})"/>, but the person can go on without it when it does not work.</summary>
    /// <returns>Whether it worked.</returns>
    public async Task<bool> TryWorkAsync(GuideText text, Func<CancellationToken, Task<Result>> work) =>
        (await RunAsync(GuideStepKind.Work, text, WithValue(work), null, true, []).ConfigureAwait(false)).Done;

    /// <summary>Changes the text while something is running, e.g. from "Press the button" to "Found it".</summary>
    /// <param name="text">The new text.</param>
    /// <param name="isWork">Whether the person has nothing to do any more. The time limit ends then too.</param>
    public void Say(GuideText text, bool isWork = false)
    {
        if (isWork) StopTimer();
        _run.Update(s => s with { Text = text, Kind = isWork ? GuideStepKind.Work : s.Kind, Until = isWork ? null : s.Until, Details = isWork ? [] : s.Details });
    }

    /// <summary>Tells how far the work is.</summary>
    /// <param name="progress">From 0 to 1.</param>
    public void Report(double progress) => _run.Update(s => s with { Progress = Math.Clamp(progress, 0, 1) });

    // ── The end ─────────────────────────────────────────────────────────────

    /// <summary>What to tell at the end.</summary>
    /// <param name="text">The text.</param>
    /// <param name="data">What the guide made, or null.</param>
    public void Done(GuideText text, object? data = null) => (DoneText, DoneData) = (text, data);

    /// <summary>Ends the guide: it did not work.</summary>
    [System.Diagnostics.CodeAnalysis.DoesNotReturn]
    public void Fail(Error error) => throw new GuideFailedException(error);

    /// <summary>
    /// What to do when the guide is stopped or fails from here on, e.g. to take back what it did. It can show steps and ask questions. The
    /// last one comes first.
    /// </summary>
    public void OnCancel(Func<GuideContext, Task> cleanUp)
    {
        ArgumentNullException.ThrowIfNull(cleanUp);
        _cleanUp.Push(cleanUp);
    }

    /// <summary>Forgets every <see cref="OnCancel"/>: what was done stays, also when the guide is stopped later.</summary>
    public void Keep() => _cleanUp.Clear();

    internal Func<GuideContext, Task>? TakeCleanUp() => _cleanUp.TryPop(out var c) ? c : null;

    // ── How it works ────────────────────────────────────────────────────────

    private static Func<CancellationToken, Task<Result<bool>>> WithValue(Func<CancellationToken, Task<Result>> run) => async ct =>
    {
        var r = await run(ct).ConfigureAwait(false);
        return r.IsFailure ? r.Error! : true;
    };

    // Shows a step and waits for the answer. In the middle of a wait (a PIN while a device is added) that one comes back afterwards.
    private async Task<(GuideAction Action, DeviceArguments Values)> PresentAsync(GuideStep step, CancellationToken cancellationToken = default)
    {
        var token = _run.Token;
        token.ThrowIfCancellationRequested();
        var outer = _run.Current;
        if (outer is not null) StopTimer();
        using var both = CancellationTokenSource.CreateLinkedTokenSource(token, cancellationToken);
        var frame = _run.Show(step);
        try
        {
            return await frame.Reply.Task.WaitAsync(_run.IsCleaning ? _owner.CleanUpTimeout : _owner.IdleTimeout, _owner.Time, both.Token).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // Nobody is there any more.
            _run.Cancel();
            token.ThrowIfCancellationRequested();
            throw new OperationCanceledException(token);
        }
        finally
        {
            _run.Leave(frame);
            if (outer is not null && !token.IsCancellationRequested) _run.Show(outer.Step with { Until = null }, outer);
        }
    }

    private async Task<(bool Done, T? Value)> RunAsync<T>(GuideStepKind kind, GuideText text, Func<CancellationToken, Task<Result<T>>> action, TimeSpan? timeout, bool canSkip, IReadOnlyList<GuideText> details)
    {
        ArgumentNullException.ThrowIfNull(action);
        while (true)
        {
            var token = _run.Token;
            token.ThrowIfCancellationRequested();
            var timedOut = false;
            Result<T> result;
            using (var stop = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                // While it works there is nothing to skip; that comes when it failed.
                GuideAction[] actions = canSkip && kind == GuideStepKind.Wait ? [GuideAction.Skip, GuideAction.Cancel] : [GuideAction.Cancel];
                var frame = _run.Show(new GuideStep { Kind = kind, Text = text, Details = details, Actions = actions, Until = timeout is { } t ? _owner.Time.GetUtcNow() + t : null });
                using var timer = timeout is { } limit ? _owner.Time.CreateTimer(_ => { timedOut = true; Stop(stop); }, null, limit, Timeout.InfiniteTimeSpan) : null;
                _stopTimer = timer is null ? null : () => timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                try
                {
                    var running = CallAsync(action, stop.Token);
                    var skipped = await Task.WhenAny(running, frame.Reply.Task).ConfigureAwait(false) != running;
                    if (skipped) Stop(stop);
                    result = await running.ConfigureAwait(false); // always to its end: what it started must be over
                    if (skipped && result.IsFailure && !token.IsCancellationRequested) return (false, default);
                }
                finally
                {
                    _stopTimer = null;
                    _run.Leave(frame);
                }
            }
            token.ThrowIfCancellationRequested();
            if (result.IsSuccess) return (true, result.Value);
            var reply = await PresentAsync(new GuideStep
            {
                Kind = GuideStepKind.Show, Text = text, Details = details, Error = result.Error,
                Problem = timedOut ? ("guide.timeout", "Nothing happened in time.") : new GuideText("", result.Error!.Message),
                Actions = canSkip ? [GuideAction.Retry, GuideAction.Skip, GuideAction.Cancel] : [GuideAction.Retry, GuideAction.Cancel],
            }).ConfigureAwait(false);
            if (reply.Action == GuideAction.Skip) return (false, default);
        }
    }

    private static async Task<Result<T>> CallAsync<T>(Func<CancellationToken, Task<Result<T>>> action, CancellationToken ct)
    {
        try { return await action(ct).ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return Error.Unavailable(DeviceProtocolsErrors.Cancelled, "Stopped."); }
    }

    private static void Stop(CancellationTokenSource source)
    {
        try { source.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private void StopTimer() => _stopTimer?.Invoke();
}
