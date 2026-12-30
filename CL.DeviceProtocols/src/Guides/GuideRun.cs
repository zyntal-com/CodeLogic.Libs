using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Guides;

/// <summary>A guide: something that people are led through step by step.</summary>
/// <param name="name">The name in code, e.g. "learn".</param>
/// <param name="label">The name for people.</param>
/// <param name="run">The steps. It returns when they are done.</param>
public sealed class Guide(string name, GuideText label, Func<GuideContext, Task> run)
{
    /// <summary>The name in code.</summary>
    public string Name => name;

    /// <summary>The name for people.</summary>
    public GuideText Label => label;

    /// <summary>What it is for, or null.</summary>
    public GuideText? Description { get; init; }

    internal Task RunAsync(GuideContext context) => run(context);

    /// <inheritdoc/>
    public override string ToString() => $"{name} ({label})";
}

/// <summary>
/// A guide that is running. Any number of screens can show it at the same time: they all see the same <see cref="Step"/>, and the first
/// answer counts.
/// </summary>
public sealed class GuideRun
{
    private readonly Lock _lock = new();
    private readonly GuideRuns _owner;
    private readonly CancellationTokenSource _stop = new();
    private readonly TaskCompletionSource<GuideStep> _end = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private CancellationTokenSource? _cleaning;
    private Frame? _frame;
    private int _number;

    // A step that is shown, and who waits for its answer.
    internal sealed class Frame
    {
        public required GuideStep Step { get; set; }
        public TaskCompletionSource<(GuideAction Action, DeviceArguments Values)> Reply { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    internal GuideRun(GuideRuns owner, Guide guide, string? subject, DeviceArguments? given)
    {
        _owner = owner;
        Guide = guide;
        Subject = subject;
        Step = new GuideStep { Kind = GuideStepKind.Work, Text = ("guide.starting", "Starting…"), Actions = [GuideAction.Cancel] };
        Context = new GuideContext(this, owner, given ?? []);
    }

    /// <summary>The number of this run, for the address of a page.</summary>
    public string Id { get; } = Guid.NewGuid().ToString("N");

    /// <summary>The guide.</summary>
    public Guide Guide { get; }

    /// <summary>What it is about, e.g. the key of a device, or null. Only one guide runs for it at a time.</summary>
    public string? Subject { get; }

    /// <summary>The step to show now.</summary>
    public GuideStep Step { get; private set; }

    /// <summary>Whether it is over.</summary>
    public bool IsFinished => Step.Kind == GuideStepKind.End;

    /// <summary>When it ended, or null.</summary>
    public DateTimeOffset? FinishedAt { get; private set; }

    /// <summary>Its last step, once it is over.</summary>
    public Task<GuideStep> Completion => _end.Task;

    /// <summary>There is a new step, or something in the step changed.</summary>
    public event Action<GuideStep>? Changed;

    internal GuideContext Context { get; }

    /// <summary>Goes on.</summary>
    public Result Next() => Reply(GuideAction.Next);

    /// <summary>Goes on without this step.</summary>
    public Result Skip() => Reply(GuideAction.Skip);

    /// <summary>Tries again what did not work.</summary>
    public Result Retry() => Reply(GuideAction.Retry);

    /// <summary>Stops the guide. What it started is cleaned up first, and it may ask how. Called again meanwhile, it stops that too.</summary>
    public Result Cancel() => Reply(GuideAction.Cancel);

    /// <summary>Sends what was filled in. Wrong values fail, and the step stays.</summary>
    public Result Answer(DeviceArguments values) => Reply(GuideAction.Answer, values);

    /// <summary>Does something in the current step.</summary>
    /// <param name="action">One of <see cref="GuideStep.Actions"/>.</param>
    /// <param name="values">What was filled in, for <see cref="GuideAction.Answer"/>.</param>
    /// <param name="step">The <see cref="GuideStep.Number"/> that the person saw, or null for the current one. An answer for an earlier step is refused.</param>
    public Result Reply(GuideAction action, DeviceArguments? values = null, int? step = null)
    {
        lock (_lock)
        {
            if (Step.Kind == GuideStepKind.End || (step is { } seen && seen != Step.Number)) return Over();
            if (!Step.Actions.Contains(action)) return Error.Validation(DeviceProtocolsErrors.Invalid, $"This step has no \"{action}\".");
            if (action != GuideAction.Cancel)
            {
                values ??= [];
                if (action == GuideAction.Answer && values.Check(Step.Fields) is { } wrong) return wrong;
                return _frame?.Reply.TrySetResult((action, values)) == true ? Result.Success() : Over();
            }
        }
        // Outside the lock: what waits goes on at once.
        (_cleaning ?? _stop).Cancel();
        return Result.Success();

        static Error Over() => Error.Conflict(DeviceProtocolsErrors.StepOver, "This step is over already.");
    }

    /// <summary>Waits until there is something newer to show, e.g. for a page that asks again and again.</summary>
    /// <param name="revision">The <see cref="GuideStep.Revision"/> that was seen last.</param>
    /// <param name="cancellationToken">Stops waiting.</param>
    public async Task<GuideStep> WaitForChangeAsync(int revision, CancellationToken cancellationToken = default)
    {
        while (true)
        {
            Task changed;
            lock (_lock)
            {
                if (Step.Revision != revision || Step.Kind == GuideStepKind.End) return Step;
                changed = _changed.Task;
            }
            await changed.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    // ── For the context ─────────────────────────────────────────────────────

    internal CancellationToken Token => (_cleaning ?? _stop).Token;

    internal bool IsCleaning => _cleaning is not null;

    internal Frame? Current { get { lock (_lock) return _frame; } }

    /// <summary>Shows a step; the frame before it is given back, to be shown again later.</summary>
    internal Frame Show(GuideStep step, Frame? again = null)
    {
        Frame frame;
        lock (_lock)
        {
            step = step with { Number = ++_number };
            frame = again ?? new Frame { Step = step };
            frame.Step = step;
            _frame = frame;
        }
        Tell(step);
        return frame;
    }

    internal void Leave(Frame frame)
    {
        lock (_lock) if (ReferenceEquals(_frame, frame)) _frame = null;
    }

    internal void Update(Func<GuideStep, GuideStep> change)
    {
        GuideStep step;
        lock (_lock)
        {
            if (_frame is not { } frame) return;
            step = frame.Step = change(frame.Step);
        }
        Tell(step);
    }

    private void Tell(GuideStep step)
    {
        TaskCompletionSource changed;
        lock (_lock)
        {
            Step = step = step with { Revision = Step.Revision + 1 };
            (changed, _changed) = (_changed, new(TaskCreationOptions.RunContinuationsAsynchronously));
        }
        changed.TrySetResult();
        foreach (var listener in Changed?.GetInvocationList() ?? [])
        {
            try { ((Action<GuideStep>)listener)(step); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { _owner.Report($"showing a step of \"{Guide.Name}\"", ex); }
        }
        _owner.Tell(this, step);
    }

    internal async Task RunAsync()
    {
        GuideStep end;
        try
        {
            await Guide.RunAsync(Context).ConfigureAwait(false);
            _stop.Token.ThrowIfCancellationRequested();
            end = new GuideStep { Kind = GuideStepKind.End, Outcome = GuideOutcome.Done, Text = Context.DoneText ?? ("guide.done", "Done."), Data = Context.DoneData };
        }
        catch (GuideFailedException failed)
        {
            await CleanUpAsync().ConfigureAwait(false);
            end = new GuideStep { Kind = GuideStepKind.End, Outcome = GuideOutcome.Failed, Text = failed.Error.Message, Error = failed.Error, Data = Context.DoneData };
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
            await CleanUpAsync().ConfigureAwait(false);
            end = new GuideStep { Kind = GuideStepKind.End, Outcome = GuideOutcome.Cancelled, Text = Context.DoneText ?? ("guide.cancelled", "Stopped."), Data = Context.DoneData };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _owner.Report($"the guide \"{Guide.Name}\"", ex);
            await CleanUpAsync().ConfigureAwait(false);
            end = new GuideStep { Kind = GuideStepKind.End, Outcome = GuideOutcome.Failed, Text = ("guide.failed", "Something went wrong."), Error = Error.Internal(DeviceProtocolsErrors.DeviceFailed, ex.Message) };
        }
        FinishedAt = _owner.Time.GetUtcNow();
        Show(end);
        _end.TrySetResult(Step);
    }

    // The last thing first. Steps in it have a token of their own; stopping once more ends what is running and goes on with the next.
    private async Task CleanUpAsync()
    {
        while (Context.TakeCleanUp() is { } step)
        {
            _cleaning = new CancellationTokenSource();
            try { await step(Context).ConfigureAwait(false); }
            catch (Exception ex) when (ex is OperationCanceledException or GuideFailedException) { }
            catch (Exception ex) when (ex is not OutOfMemoryException) { _owner.Report($"cleaning up \"{Guide.Name}\"", ex); }
        }
    }
}

internal sealed class GuideFailedException(Error error) : Exception(error.Message)
{
    public Error Error => error;
}
