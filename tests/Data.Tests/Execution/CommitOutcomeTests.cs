using System.Data;
using System.Data.Common;
using System.Runtime.CompilerServices;
using CL.Data.Caching;
using CL.Data.Errors;
using CL.Data.Execution;
using CL.Data.Sqlite;
using CodeLogic.Core.Results;

namespace Data.Tests.Execution;

public sealed class CommitOutcomeTests
{
    [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
    private static extern DataTransaction Wrap(Database owner, DbConnection connection, DbTransaction transaction, IReadOnlyList<string> teardown);

    private sealed class LostReply(DbTransaction inner, Exception fault) : DbTransaction
    {
        public override IsolationLevel IsolationLevel => inner.IsolationLevel;
        protected override DbConnection? DbConnection => inner.Connection;
        public override void Commit()
        {
            inner.Commit();
            throw fault;
        }
        public override void Rollback() => inner.Rollback();
        public override ValueTask DisposeAsync() => ValueTask.FromException(new IOException("connection gone"));
    }

    [Theory]
    [InlineData("network")]
    [InlineData("timeout")]
    [InlineData("cancel")]
    [InlineData("driver")]
    public async Task Lost_reply_after_durable_commit_is_terminal_and_invalidates(string reason)
    {
        using var cache = new DataCache();
        await using var db = Database.Create("commit", SqliteDataProvider.Instance,
            new() { Provider = "sqlite", Database = ":memory:" }, new DatabaseOptions { Cache = cache }).ValueOrThrow();
        var connection = await db.Primary.DataSource.OpenConnectionAsync();
        await using var inner = await connection.BeginTransactionAsync();
        Exception fault = reason switch
        {
            "network" => new IOException(),
            "timeout" => new TimeoutException(),
            "cancel" => new OperationCanceledException(),
            _ => new InvalidOperationException()
        };
        await using var tx = Wrap(db, connection, new LostReply(inner, fault), []);
        await using var command = connection.CreateCommand();
        command.Transaction = inner;
        command.CommandText = "CREATE TABLE lost_reply (v INTEGER); INSERT INTO lost_reply VALUES (1)";
        await command.ExecuteNonQueryAsync();
        var invalidated = 0;
        cache.Invalidated += _ => invalidated++;
        tx.MarkWritten();
        tx.DeferInvalidation(["commit|*"]);
        var result = await tx.CommitAsync();
        command.Transaction = null;
        command.CommandText = "SELECT COUNT(*) FROM lost_reply";
        Assert.Equal(1L, await command.ExecuteScalarAsync());
        Assert.Equal(DataErrors.CommitUnconfirmedCode, result.Error!.Code);
        Assert.NotNull(result.Error.InnerError);
        Assert.True((await tx.CommitAsync()).IsFailure);
        Assert.True((await tx.SavepointAsync("later")).IsFailure);
        Assert.Equal(1, invalidated);
        Assert.Equal(DataErrors.CommitUnconfirmedCode, (await tx.RollbackAsync()).Error!.Code);
    }

    [Fact]
    public async Task A_broken_cache_subscriber_is_observable_without_failing_commit()
    {
        using var listener = new System.Diagnostics.Metrics.MeterListener();
        var observed = 0;
        listener.InstrumentPublished = (instrument, meter) =>
        {
            if (instrument.Name == "cl.data.recovery.failures") meter.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
        {
            foreach (var tag in tags)
                if (Equals(tag.Value, "cache.subscriber")) Interlocked.Increment(ref observed);
        });
        listener.Start();
        using var cache = new DataCache();
        cache.Invalidated += _ => throw new InvalidOperationException();
        await using var db = Database.Create("cache", SqliteDataProvider.Instance,
            new() { Provider = "sqlite", Database = ":memory:" }, new DatabaseOptions { Cache = cache }).ValueOrThrow();
        await using var tx = (await db.BeginTransactionAsync()).ValueOrThrow();
        (await tx.Db.ExecuteSqlAsync($"CREATE TABLE committed (v INTEGER)")).ValueOrThrow();
        (await tx.CommitAsync()).ThrowIfFailure();
        Assert.True(observed > 0);
    }

    [Fact]
    public async Task Deferred_constraint_rejection_and_pre_cancel_are_definite()
    {
        await using var db = Database.Create("reject", SqliteDataProvider.Instance,
            new() { Provider = "sqlite", Database = ":memory:" }).ValueOrThrow();
        await using var tx = (await db.BeginTransactionAsync()).ValueOrThrow();
        (await tx.Db.ExecuteSqlAsync($"CREATE TABLE parent (id INTEGER PRIMARY KEY)")).ValueOrThrow();
        (await tx.Db.ExecuteSqlAsync($"CREATE TABLE child (id INTEGER REFERENCES parent(id) DEFERRABLE INITIALLY DEFERRED)")).ValueOrThrow();
        (await tx.Db.ExecuteSqlAsync($"INSERT INTO child VALUES (1)")).ValueOrThrow();
        Assert.Equal(DataErrors.CancelledCode, (await tx.CommitAsync(new CancellationToken(true))).Error!.Code);
        Assert.Equal(DataErrors.ForeignKeyViolationCode, (await tx.CommitAsync()).Error!.Code);
        (await tx.RollbackAsync()).ThrowIfFailure();
    }
}
