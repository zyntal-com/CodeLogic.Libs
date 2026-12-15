using System.Data.Common;
using CL.Data.Configuration;
using CL.Data.Errors;
using CL.Data.Execution;
using CL.Data.Pipeline;
using CL.Data.Sql;
using CL.Data.Sqlite;
using CodeLogic.Core.Results;

namespace Data.Tests.Execution;

/// <summary>A half-open circuit admits one trial: a trial that ends in an exception must give its place back.</summary>
public sealed class BreakerLeaseTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UnixEpoch.AddYears(50);
        public override DateTimeOffset GetUtcNow() => Now;
        public override long GetTimestamp() => Now.Ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    }

    [Fact]
    public async Task An_exception_in_the_trial_call_does_not_block_the_circuit()
    {
        var clock = new Clock();
        await using var db = Database.Create("lease", SqliteDataProvider.Instance, new DataConnectionConfig
        {
            Provider = "sqlite", Database = ":memory:", CircuitBreakerThreshold = 1, CircuitBreakSeconds = 5,
        }, new DatabaseOptions { Time = clock }).ValueOrThrow();
        Assert.True(db.Primary.Breaker!.TryAcquire(out var lease));
        lease.Failure();
        clock.Now = clock.Now.AddSeconds(6);

        var pipeline = new CommandPipeline([new ResilienceMiddleware(null, clock)]);
        CommandContext Context() => new(db, new CommandSpec("SELECT 1", []), CommandKind.Scalar, default);
        await Assert.ThrowsAsync<InvalidProgramException>(async () => await pipeline.ExecuteAsync<int>(Context(), _ => throw new InvalidProgramException()));
        Assert.Equal(7, (await pipeline.ExecuteAsync(Context(), _ => ValueTask.FromResult(Result<int>.Success(7)))).ValueOrThrow());
        Assert.Equal(1L, (await db.SqlScalarAsync<long>(SqlText.Raw("SELECT 1"))).ValueOrThrow());
    }
}
