using CL.Data.Caching;
using CL.Data.Errors;
using CodeLogic.Core.Results;
using Xunit;

namespace Data.Tests.Caching;

/// <summary>Concurrent misses share one load, but every caller observes only its own cancellation.</summary>
public sealed class DataCacheCancellationTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);
    private static readonly CachePolicy Policy = CachePolicy.For(TimeSpan.FromMinutes(5));

    private static Result<(object Value, long Size, IReadOnlyList<string> Tags)> Loaded(object value) =>
        Result<(object Value, long Size, IReadOnlyList<string> Tags)>.Success((value, 1L, (IReadOnlyList<string>)["main|table:t"]));

    /// <summary>A load that waits for <paramref name="gate"/> and reports cancellation as a result, as the database loader does.</summary>
    private static Func<CancellationToken, ValueTask<Result<(object Value, long Size, IReadOnlyList<string> Tags)>>> Gated(
        TaskCompletionSource gate, object value, Action? started = null) => async token =>
    {
        started?.Invoke();
        try
        {
            await gate.Task.WaitAsync(token);
        }
        catch (OperationCanceledException)
        {
            return DataErrors.Cancelled();
        }
        return Loaded(value);
    };

    [Fact]
    public async Task A_waiter_gets_a_real_result_when_the_caller_that_started_the_load_is_cancelled()
    {
        var cache = new DataCache();
        var key = (UInt128)7;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancelA = new CancellationTokenSource();
        var bLoads = 0;

        var a = cache.GetOrLoadAsync(key, Policy, Gated(gate, "from A"), cancelA.Token).AsTask();
        var b = cache.GetOrLoadAsync(key, Policy, _ =>
        {
            Interlocked.Increment(ref bLoads);
            return ValueTask.FromResult(Loaded("from B"));
        }, CancellationToken.None).AsTask();
        Assert.Equal(0, bLoads);                                             // B joined A's load

        await cancelA.CancelAsync();

        Assert.Equal(DataErrors.CancelledCode, (await a.WaitAsync(Limit)).Error!.Code);
        Assert.Equal("from B", (await b.WaitAsync(Limit)).ValueOrThrow());   // B was not cancelled: it loaded for itself
        Assert.Equal(1, bLoads);
        Assert.Equal("from B", (await cache.GetOrLoadAsync(key, Policy, _ => throw new InvalidOperationException("cached"), CancellationToken.None)).ValueOrThrow());
    }

    [Fact]
    public async Task A_cancelled_waiter_returns_at_once_and_leaves_the_load_to_the_others()
    {
        var cache = new DataCache();
        var key = (UInt128)8;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancelB = new CancellationTokenSource();
        var loads = 0;

        var a = cache.GetOrLoadAsync(key, Policy, Gated(gate, "from A", () => Interlocked.Increment(ref loads)), CancellationToken.None).AsTask();
        var b = cache.GetOrLoadAsync(key, Policy, Gated(gate, "from B", () => Interlocked.Increment(ref loads)), cancelB.Token).AsTask();

        await cancelB.CancelAsync();
        Assert.Equal(DataErrors.CancelledCode, (await b.WaitAsync(Limit)).Error!.Code);   // while A's load is still running
        Assert.False(a.IsCompleted);

        // A third caller still joins the load in flight.
        var c = cache.GetOrLoadAsync(key, Policy, Gated(gate, "from C", () => Interlocked.Increment(ref loads)), CancellationToken.None).AsTask();
        gate.SetResult();
        Assert.Equal("from A", (await a.WaitAsync(Limit)).ValueOrThrow());
        Assert.Equal("from A", (await c.WaitAsync(Limit)).ValueOrThrow());
        Assert.Equal(1, loads);
    }

    [Fact]
    public async Task The_caller_that_started_the_load_still_sees_its_own_cancellation()
    {
        var cache = new DataCache();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancel = new CancellationTokenSource();

        var only = cache.GetOrLoadAsync((UInt128)9, Policy, Gated(gate, "never"), cancel.Token).AsTask();
        await cancel.CancelAsync();

        Assert.Equal(DataErrors.CancelledCode, (await only.WaitAsync(Limit)).Error!.Code);
    }
}
