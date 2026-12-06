using CL.Data.Caching;
using CL.Data.Configuration;
using CL.Data.Errors;
using CL.Data.Execution;
using CL.Data.Pipeline;
using CL.Data.Routing;
using CL.Data.Sql;
using CodeLogic.Core.Results;

namespace Data.Conformance;

/// <summary>
/// Execution behaviour every provider must share: identities written back by multi-row inserts, cancellation reported as a
/// result, read-your-writes after writes that bypass the pipeline, and the database invalidation bus under late commits.
/// </summary>
public abstract class ExecutionFixesConformance(ProviderFixture fixture) : ConformanceSuite(fixture)
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    private static Product New(string sku) => new() { Sku = sku, Name = sku, Price = 1m, Stock = 1 };

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 10, 31, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>Remembers which node served the last read.</summary>
    private sealed class ReadNode : IDataInterceptor
    {
        public string? Last { get; private set; }

        public ValueTask OnExecutedAsync(CommandContext context, CodeLogic.Core.Results.Error? error)
        {
            if (!context.IsWrite && !context.InTransaction) Last = context.Node?.Name ?? "primary";
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>Holds the first read (once armed) until released or until that read's own token is cancelled.</summary>
    private sealed class HeldRead : IDataInterceptor
    {
        public bool AllowsCachedReads => true;
        private int _held;
        public bool Armed { get; set; }
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async ValueTask<CodeLogic.Core.Results.Error?> OnExecutingAsync(CommandContext context)
        {
            if (!Armed || context.IsWrite || Interlocked.Exchange(ref _held, 1) == 1) return null;
            Entered.TrySetResult();
            try
            {
                await Release.Task.WaitAsync(context.CancellationToken);
            }
            catch (OperationCanceledException)
            {
                return DataErrors.Cancelled();
            }
            return null;
        }
    }

    [SkippableFact]
    public async Task Insert_many_writes_back_the_identities_the_database_assigned()
    {
        RequireProvider();
        var rows = Enumerable.Range(1, 5).Select(i => New($"ID-{i}")).ToList();
        (await Db.Repository<Product>().InsertManyAsync(rows)).ValueOrThrow();

        var stored = (await Db.Query<Product>().OrderBy(p => p.Sku).ToListAsync()).ValueOrThrow();
        Assert.Equal(stored.Select(p => (p.Sku, p.Id)), rows.Select(p => (p.Sku, p.Id)));
        Assert.Equal(5, rows.Select(p => p.Id).Distinct().Count());
    }

    [SkippableFact]
    public async Task In_transaction_reports_cancellation_during_the_retry_backoff_as_a_result()
    {
        RequireProvider();
        using var cancel = new CancellationTokenSource();
        var attempts = 0;

        // The unit fails with a deadlock (retried after a backoff) and the caller gives up while it waits.
        var result = await Db.InTransactionAsync<int>(async (_, _) =>
        {
            attempts++;
            await cancel.CancelAsync();
            return DataErrors.Deadlock("simulated");
        }, ct: cancel.Token);

        Assert.True(result.IsFailure);
        Assert.Equal(DataErrors.CancelledCode, result.Error!.Code);
        Assert.Equal(1, attempts);
    }

    [SkippableFact]
    public async Task A_cancelled_caller_does_not_fail_other_callers_of_the_same_cached_query()
    {
        RequireProvider();
        var held = new HeldRead();
        await using var db = Fixture.CreateDatabase(new DatabaseOptions { Cache = new DataCache(), Interceptors = [held] });
        (await db.Repository<Product>().InsertManyAsync([New("CC-1"), New("CC-2")])).ValueOrThrow();
        held.Armed = true;

        using var cancelA = new CancellationTokenSource();
        var a = db.Query<Product>().WithCache().CountAsync(cancelA.Token).AsTask();
        await held.Entered.Task.WaitAsync(Limit);                            // A's read is in flight
        var b = db.Query<Product>().WithCache().CountAsync().AsTask();       // B joins it
        await cancelA.CancelAsync();

        var cancelled = await a.WaitAsync(Limit);
        Assert.True(cancelled.IsFailure);
        Assert.Equal(DataErrors.CancelledCode, cancelled.Error!.Code);
        Assert.Equal(2L, (await b.WaitAsync(Limit)).ValueOrThrow());         // B was not cancelled
    }

    [SkippableFact]
    public async Task Reads_stay_on_the_primary_after_a_commit_a_bulk_copy_and_a_raw_connection()
    {
        RequireProvider();
        Skip.If(Fixture.Provider.ReplicaProbe is null, $"{Fixture.Provider.Name} has no replicas.");
        var clock = new Clock();
        var node = new ReadNode();
        var config = new DataConnectionConfig
        {
            Provider = Db.Config.Provider,
            ConnectionString = Db.Config.ConnectionString,
            MySql = Db.Config.MySql,
            PostgreSql = Db.Config.PostgreSql,
            SqlServer = Db.Config.SqlServer,
            ReadPreference = ReadPreference.PreferReplica,
            StickyAfterWriteMs = 1000,
            Replicas = [new ReplicaConfig { Name = "self", ConnectionString = Db.Config.ConnectionString }],
        };
        await using var db = Database.Create("sticky", Fixture.Provider, config, new DatabaseOptions { Time = clock, Interceptors = [node] }).ValueOrThrow();

        async Task<string?> ReadAsync()
        {
            (await db.Query<Product>().CountAsync()).ValueOrThrow();
            return node.Last;
        }

        Assert.Equal("self", await ReadAsync());

        // A transaction that writes early and commits after the window of its statement: the window starts at the commit.
        await using (var tx = (await db.BeginTransactionAsync()).ValueOrThrow())
        {
            (await tx.Repository<Product>().InsertAsync(New("ST-1"))).ValueOrThrow();
            clock.Now = clock.Now.AddMilliseconds(1200);
            (await tx.CommitAsync()).ThrowIfFailure();
        }
        clock.Now = clock.Now.AddMilliseconds(50);
        Assert.Equal("primary", await ReadAsync());
        clock.Now = clock.Now.AddSeconds(2);
        Assert.Equal("self", await ReadAsync());

        // A transaction that only read leaves reads on the replicas.
        await using (var tx = (await db.BeginTransactionAsync()).ValueOrThrow())
        {
            (await tx.Query<Product>().CountAsync()).ValueOrThrow();
            (await tx.CommitAsync()).ThrowIfFailure();
        }
        Assert.Equal("self", await ReadAsync());

        (await db.Bulk<Product>().InsertAsync([New("ST-2"), New("ST-3")])).ValueOrThrow();
        Assert.Equal("primary", await ReadAsync());
        clock.Now = clock.Now.AddSeconds(2);
        Assert.Equal("self", await ReadAsync());

        (await db.WithConnectionAsync(static (_, _, _) => ValueTask.FromResult(0))).ValueOrThrow();
        Assert.Equal("primary", await ReadAsync());
        clock.Now = clock.Now.AddSeconds(2);
        Assert.Equal("self", await ReadAsync());
    }

    [SkippableFact]
    public async Task Database_bus_delivers_a_row_that_commits_after_a_row_with_a_higher_id()
    {
        RequireProvider();
        Skip.IfNot(Db.Provider.Name is "mysql" or "postgresql",
            "Needs a writer and readers that do not wait for an uncommitted insert (SQLite has one writer; SQL Server readers block).");
        await using var subscriber = new DatabaseCacheBus(Db);
        await using var publisher = new DatabaseCacheBus(Db);
        List<string> received = [];
        subscriber.Subscribe(received.AddRange);
        (await subscriber.PollAsync()).ValueOrThrow();                       // creates the table

        var late = $"late-{Guid.NewGuid():N}|*";
        var later = $"later-{Guid.NewGuid():N}|*";
        await using (var tx = (await Db.BeginTransactionAsync()).ValueOrThrow())
        {
            // Another node's insert takes its id now but commits after the next row.
            (await tx.Db.ExecuteSqlAsync(
                $"INSERT INTO {Sql.Identifier(DatabaseCacheBus.Table)} ({Sql.Identifier("node")}, {Sql.Identifier("tags")}, {Sql.Identifier("created_at")}) VALUES ({"slow-node"}, {late}, {DateTimeOffset.UtcNow})")).ValueOrThrow();
            await publisher.PublishAsync([later]);
            (await subscriber.PollAsync()).ValueOrThrow();
            Assert.Contains(later, received);
            Assert.DoesNotContain(late, received);
            (await tx.CommitAsync()).ThrowIfFailure();
        }

        (await subscriber.PollAsync()).ValueOrThrow();
        Assert.Contains(late, received);                                     // the lower id is still delivered

        (await subscriber.PollAsync()).ValueOrThrow();                       // and nothing is delivered twice
        Assert.Single(received, t => t == late);
        Assert.Single(received, t => t == later);
    }
}
