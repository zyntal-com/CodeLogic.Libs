using CL.Common.Resilience;
using CL.Data.Errors;
using CL.Data.Execution;
using CodeLogic.Core.Results;

namespace CL.Data.Pipeline;

/// <summary>
/// The innermost built-in step: retries transient failures with backoff and jitter, and guards every node with its
/// circuit breaker.
/// <list type="bullet">
/// <item>Never inside a user transaction: the transaction is no longer usable after a failure, so only the caller can retry it.</item>
/// <item>Reads retry every transient failure. Writes retry only when opening failed.
/// A statement error cannot rule out an already committed prefix of a batch.</item>
/// <item>The breaker counts node failures only (unreachable, connection lost), not deadlocks, timeouts of slow queries or
/// constraint violations. An open circuit fails fast with <c>data.circuit_open</c>.</item>
/// <item>A failed retry returns the last CL.Data error unchanged, so callers keep matching on <c>data.*</c> codes.</item>
/// </list>
/// </summary>
internal sealed class ResilienceMiddleware(RetryPolicy? retry, TimeProvider time, TimeSpan? budget = null) : ICommandMiddleware
{
    [System.Runtime.CompilerServices.AsyncMethodBuilder(typeof(System.Runtime.CompilerServices.PoolingAsyncValueTaskMethodBuilder<>))]
    public async ValueTask<Result<T>> InvokeAsync<T>(CommandContext context, CommandNext<T> next)
    {
        if (context.InTransaction) return await next.InvokeAsync(context).ConfigureAwait(false);

        var maxAttempts = retry?.Options.MaxAttempts ?? 1;
        var started = budget is null ? 0 : time.GetTimestamp();
        for (var attempt = 1; ; attempt++)
        {
            context.Attempt = attempt;
            context.FailedTransient = false;
            context.FailedOpening = false;

            var node = context.Node ?? context.Database.Primary;
            var breaker = node.Breaker;
            CircuitLease lease = default;
            if (breaker is not null && !breaker.TryAcquire(out lease))
                return DataErrors.CircuitOpen(node.Name, $"The circuit for node '{node.Name}' is open after repeated failures; retry later.");

            Result<T> result;
            try
            {
                result = await next.InvokeAsync(context).ConfigureAwait(false);
            }
            catch
            {
                // Failures are results; an exception comes from caller code or a defect. Give the lease back: a half-open
                // circuit admits one trial at a time and would otherwise reject every later command.
                lease.Ignore();
                throw;
            }
            if (result.IsSuccess)
            {
                lease.Success();
                return result;
            }

            var error = result.Error!;
            if (IsNodeFailure(context, error)) lease.Failure();
            else lease.Ignore();

            if (attempt >= maxAttempts || !IsRetryable(context, error) || context.CancellationToken.IsCancellationRequested)
                return result;
            CL.Data.Telemetry.DataTelemetry.Retries.Add(1, new KeyValuePair<string, object?>("db.namespace", context.Database.Name),
                new("error.type", error.Code));
            var delay = retry!.GetDelay(attempt);
            // The budget covers the attempts and the waits between them: no retry starts once it is spent.
            if (budget is { } total && time.GetElapsedTime(started) + delay >= total) return result;
            try
            {
                await Task.Delay(delay, time, context.CancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return result;
            }
        }
    }

    // Rejected credentials are a configuration problem, not a sick node: neither retried nor counted by the breaker.
    private static bool IsNodeFailure(CommandContext context, Error error) =>
        error.Code is not (DataErrors.AccessDeniedCode or DataErrors.PoolExhaustedCode) && (context.FailedOpening || error.Code == DataErrors.UnavailableCode);

    private static bool IsRetryable(CommandContext context, Error error)
    {
        if (!context.FailedTransient && !context.FailedOpening) return false;
        // A full pool was already waited on for the whole connect timeout.
        if (error.Code is DataErrors.AccessDeniedCode or DataErrors.PoolExhaustedCode) return false;
        if (!context.IsWrite) return true;
        // Other writes may have committed something; a deadlocked upsert marked as repeatable is safe to send again.
        return context.FailedOpening || (context.RepeatOnDeadlock && error.Code == DataErrors.DeadlockCode);
    }
}
