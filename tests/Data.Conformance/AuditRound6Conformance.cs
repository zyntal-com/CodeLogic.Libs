using CL.Data;
using CL.Data.Backup;
using CL.Data.Bulk;
using CL.Data.Caching;
using CL.Data.Errors;
using CL.Data.Execution;
using CL.Data.Mapping.Conversion;
using CL.Data.Query;
using CL.Data.Schema;
using CL.Data.Sql;
using CodeLogic.Core.Results;

namespace Data.Conformance;

/// <summary>A row with unsigned, byte, date and duration columns.</summary>
[Table(Name = "r6_values")]
public sealed class R6Value
{
    /// <summary>Key.</summary>
    [Column(Primary = true)] public int Id { get; set; }
    /// <summary>An unsigned counter.</summary>
    public uint Count { get; set; }
    /// <summary>A byte.</summary>
    public byte Small { get; set; }
    /// <summary>A UTC time.</summary>
    public DateTime At { get; set; }
    /// <summary>A UTC time or null.</summary>
    public DateTime? Maybe { get; set; }
    /// <summary>A duration.</summary>
    public TimeSpan Span { get; set; }
    /// <summary>A floating-point number.</summary>
    public double Ratio { get; set; }
}

/// <summary>A row with every integer type databases lack.</summary>
[Table(Name = "r6_unsigned")]
public sealed class R6Unsigned
{
    /// <summary>Key.</summary>
    [Column(Primary = true)] public uint Id { get; set; }
    /// <summary>A 16-bit number.</summary>
    public ushort Small { get; set; }
    /// <summary>A 64-bit number.</summary>
    public ulong Large { get; set; }
    /// <summary>A signed byte.</summary>
    public sbyte Tiny { get; set; }
    /// <summary>A number or null.</summary>
    public uint? Maybe { get; set; }
}

/// <summary>A table whose name is the keyword of upserts.</summary>
[Table(Name = "excluded")]
public sealed class R6Excluded
{
    /// <summary>Key.</summary>
    [Column(Primary = true)] public int Id { get; set; }
    /// <summary>A number.</summary>
    public int Value { get; set; }
}

/// <summary>One half of a foreign-key cycle.</summary>
[Table(Name = "r6_ring_a")]
public sealed class R6RingA
{
    /// <summary>Key.</summary>
    [Column(Primary = true)] public int Id { get; set; }
    /// <summary>The other half.</summary>
    [ForeignKey<R6RingB>(nameof(R6RingB.Id))] public int? OtherId { get; set; }
}

/// <summary>The other half of the cycle.</summary>
[Table(Name = "r6_ring_b")]
public sealed class R6RingB
{
    /// <summary>Key.</summary>
    [Column(Primary = true)] public int Id { get; set; }
    /// <summary>The first half.</summary>
    [ForeignKey<R6RingA>(nameof(R6RingA.Id))] public int? OtherId { get; set; }
}

/// <summary>The first version of a table.</summary>
[Table(Name = "r6_evolved")]
public sealed class R6Before
{
    /// <summary>Key.</summary>
    [Column(Primary = true)] public int Id { get; set; }
    /// <summary>Becomes a required text.</summary>
    public int? Number { get; set; }
}

/// <summary>The next version: a retyped, tightened column and required columns of every awkward type.</summary>
[Table(Name = "r6_evolved")]
public sealed class R6After
{
    /// <summary>Key.</summary>
    [Column(Primary = true)] public int Id { get; set; }
    /// <summary>Was a nullable number.</summary>
    [Column(Size = 20)] public string Number { get; set; } = "";
    /// <summary>Binary.</summary>
    [Column(Size = 50)] public byte[] Data { get; set; } = [];
    /// <summary>JSON.</summary>
    [Column(DataType = DataType.Json)] public string Json { get; set; } = "{}";
    /// <summary>Duration.</summary>
    public TimeSpan Span { get; set; }
    /// <summary>Date and time.</summary>
    public DateTime At { get; set; }
    /// <summary>Point in time.</summary>
    public DateTimeOffset Point { get; set; }
    /// <summary>Date.</summary>
    public DateOnly Day { get; set; }
    /// <summary>Time of day.</summary>
    public TimeOnly Clock { get; set; }
    /// <summary>Price.</summary>
    public decimal Price { get; set; }
    /// <summary>Identifier.</summary>
    public Guid Ref { get; set; }
}

/// <summary>A row with a nullable binary column.</summary>
[Table(Name = "r6_blobs")]
public sealed class R6Blob
{
    /// <summary>Key.</summary>
    [Column(Primary = true)] public int Id { get; set; }
    /// <summary>Binary.</summary>
    [Column(Size = 50)] public byte[]? Data { get; set; }
}

/// <summary>A value with a converter.</summary>
/// <param name="Text">Its text.</param>
public sealed record R6Wrapped(string Text);

/// <summary>Regression suite of audit round 6.</summary>
public abstract class AuditRound6Conformance(ProviderFixture fixture) : ConformanceSuite(fixture)
{
    private sealed class WrappedConverter : ValueConverter<R6Wrapped, string>
    {
        public override string ToStore(R6Wrapped value) => value.Text;
        public override R6Wrapped FromStore(string value) => new(value);
    }

    private static CL.Data.Mapping.EntityMap Map<T>() => CL.Data.Mapping.EntityAccessorRegistry.Get<T>().ValueOrThrow().Map;

    private async Task DropAsync(string table) =>
        (await Db.ExecuteSqlAsync($"DROP TABLE IF EXISTS {Sql.Identifier(table)}")).ValueOrThrow();

    private async Task FreshAsync<T>()
    {
        await DropAsync(Map<T>().GetNames(Db.NamingPolicy).Table);
        (await Db.Schema.SyncAsync<T>(new SchemaSyncOptions { Level = SchemaSyncLevel.Safe, Force = true })).ValueOrThrow();
    }

    private static readonly DateTime Noon = new(2026, 7, 1, 12, 0, 0, DateTimeKind.Utc);

    private static R6Value Row(int id, TimeSpan span = default) => new() { Id = id, Count = 10, Small = 200, At = Noon, Maybe = Noon, Span = span, Ratio = 1.5 };

    [SkippableFact]
    public async Task An_unsigned_column_is_decremented()
    {
        RequireProvider();
        await FreshAsync<R6Value>();
        (await Db.Repository<R6Value>().InsertAsync(Row(1))).ValueOrThrow();
        Assert.True((await Db.Repository<R6Value>().DecrementAsync<uint>(1, x => x.Count)).ValueOrThrow());
        Assert.True((await Db.Repository<R6Value>().DecrementAsync(1, x => x.Count, 4u)).ValueOrThrow());
        Assert.Equal(5u, (await Db.Repository<R6Value>().GetByIdAsync(1)).ValueOrThrow()!.Count);
    }

    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Integer_types_the_database_lacks_are_written_and_read(bool bulk)
    {
        RequireProvider();
        await FreshAsync<R6Unsigned>();
        // SQL Server's only 8-bit type is unsigned.
        sbyte tiny = Db.Provider.Name == "sqlserver" ? (sbyte)5 : (sbyte)-5;
        R6Unsigned[] rows =
        [
            new() { Id = 1, Small = 30_000, Large = 5_000_000_000, Tiny = tiny },
            new() { Id = 2, Small = 2, Large = 2, Tiny = 2, Maybe = 7 },
        ];
        if (bulk) (await Db.Bulk<R6Unsigned>().InsertAsync(rows)).ValueOrThrow();
        else (await Db.Repository<R6Unsigned>().InsertManyAsync(rows)).ValueOrThrow();
        var read = (await Db.Query<R6Unsigned>().OrderBy(x => x.Id).ToListAsync()).ValueOrThrow();
        Assert.Equal(rows.Select(r => (r.Id, r.Small, r.Large, r.Tiny, r.Maybe)), read.Select(r => (r.Id, r.Small, r.Large, r.Tiny, r.Maybe)));
        var large = 4_000_000_000UL;
        Assert.Equal(1u, Assert.Single((await Db.Query<R6Unsigned>().Where(x => x.Large > large && x.Small == 30_000).ToListAsync()).ValueOrThrow()).Id);
        Assert.NotNull((await Db.Repository<R6Unsigned>().GetByIdAsync(2u)).ValueOrThrow());
    }

    [SkippableFact]
    public async Task A_byte_above_127_is_stored()
    {
        RequireProvider();
        await FreshAsync<R6Value>();
        (await Db.Repository<R6Value>().InsertAsync(Row(1))).ValueOrThrow();
        Assert.Equal(1L, (await Db.Query<R6Value>().Where(x => x.Small == 200).CountAsync()).ValueOrThrow());
        // The second sync sees no difference.
        Assert.Empty((await Db.Schema.ScriptAsync([Map<R6Value>()], SchemaSyncLevel.Full)).ValueOrThrow().Tables);
    }

    [SkippableFact]
    public async Task Dates_are_utc_wherever_they_are_read()
    {
        RequireProvider();
        await FreshAsync<R6Value>();
        (await Db.Repository<R6Value>().InsertAsync(Row(1))).ValueOrThrow();
        var row = (await Db.Repository<R6Value>().GetByIdAsync(1)).ValueOrThrow()!;
        DateTime[] read =
        [
            row.At, row.Maybe!.Value,
            (await Db.Query<R6Value>().Select(x => x.At).ToListAsync()).ValueOrThrow()[0],
            (await Db.Query<R6Value>().Select(x => x.Maybe).ToListAsync()).ValueOrThrow()[0]!.Value,
            (await Db.Query<R6Value>().MaxAsync(x => x.At)).ValueOrThrow()!.Value,
        ];
        Assert.All(read, at => Assert.Equal((Noon, DateTimeKind.Utc), (at, at.Kind)));
    }

    [SkippableFact]
    public async Task Durations_are_ordered_and_compared_by_length()
    {
        RequireProvider();
        await FreshAsync<R6Value>();
        // SQL Server's time(7) holds less than a day.
        TimeSpan[] spans = Db.Provider.Name == "sqlserver"
            ? [TimeSpan.FromHours(2), TimeSpan.FromHours(10), TimeSpan.FromTicks(5), TimeSpan.FromHours(9)]
            : [TimeSpan.FromHours(2), TimeSpan.FromDays(10), TimeSpan.FromHours(-30), TimeSpan.FromDays(9), TimeSpan.FromHours(-1)];
        (await Db.Repository<R6Value>().InsertManyAsync(spans.Select((span, i) => Row(i + 1, span)).ToArray())).ValueOrThrow();
        var sorted = spans.Order().ToArray();
        var pivot = TimeSpan.FromHours(9);
        var second = spans[1];

        Assert.Equal(sorted, (await Db.Query<R6Value>().OrderBy(x => x.Span).Select(x => x.Span).ToListAsync()).ValueOrThrow());
        Assert.Equal(spans.OrderDescending(), (await Db.AsQueryable<R6Value>().OrderByDescending(x => x.Span).ToDataListAsync()).ValueOrThrow().Select(x => x.Span));
        Assert.Equal(spans.LongCount(s => s > pivot), (await Db.Query<R6Value>().Where(x => x.Span > pivot).CountAsync()).ValueOrThrow());
        Assert.Equal(spans.LongCount(s => s <= pivot), (await Db.Query<R6Value>().Where(x => pivot >= x.Span).CountAsync()).ValueOrThrow());
        Assert.Equal(1L, (await Db.Query<R6Value>().Where(x => x.Span == second).CountAsync()).ValueOrThrow());
        Assert.Equal(sorted[^1], (await Db.Query<R6Value>().MaxAsync(x => x.Span)).ValueOrThrow());
        Assert.Equal(sorted[0], (await Db.Query<R6Value>().MinAsync(x => x.Span)).ValueOrThrow());
        var group = Assert.Single((await Db.Query<R6Value>().GroupBy(x => x.Count)
            .Select(g => new { Min = g.Min(x => x.Span), Max = g.Max(x => x.Span) }).ToListAsync()).ValueOrThrow());
        Assert.Equal((sorted[0], sorted[^1]), (group.Min, group.Max));

        List<TimeSpan> paged = [];
        string? cursor = null;
        do
        {
            var page = (await Db.Query<R6Value>().OrderBy(x => x.Span).ToCursorPageAsync(2, cursor)).ValueOrThrow();
            paged.AddRange(page.Items.Select(x => x.Span));
            cursor = page.NextCursor;
        } while (cursor is not null);
        Assert.Equal(sorted, paged);
    }

    [SkippableFact]
    public async Task Infinity_is_bound_not_written_into_the_sql()
    {
        RequireProvider();
        Skip.If(Db.Provider.Name is "mysql" or "sqlserver", "The database has no infinity.");
        await FreshAsync<R6Value>();
        (await Db.Repository<R6Value>().InsertAsync(Row(1))).ValueOrThrow();
        Assert.Equal(1L, (await Db.Query<R6Value>().Where(x => x.Ratio < double.PositiveInfinity).CountAsync()).ValueOrThrow());
        Assert.Equal(0L, (await Db.Query<R6Value>().Where(x => x.Ratio < double.NegativeInfinity).CountAsync()).ValueOrThrow());
    }

    [SkippableFact]
    public async Task Upserts_with_repeated_keys_keep_the_last_row_in_a_table_named_excluded()
    {
        RequireProvider();
        await FreshAsync<R6Excluded>();
        var repo = Db.Repository<R6Excluded>();
        (await repo.UpsertManyAsync([new() { Id = 1, Value = 1 }, new() { Id = 2, Value = 2 }, new() { Id = 1, Value = 3 }, new() { Id = 1, Value = 4 }])).ValueOrThrow();
        (await repo.UpsertAsync(new R6Excluded { Id = 2, Value = 9 })).ValueOrThrow();
        Assert.Equal([(1, 4), (2, 9)], (await Db.Query<R6Excluded>().OrderBy(x => x.Id).ToListAsync()).ValueOrThrow().Select(x => (x.Id, x.Value)));
        await DropAsync("excluded");
    }

    [SkippableFact]
    public async Task Tables_that_reference_each_other_are_created()
    {
        RequireProvider();
        var sqlite = Db.Provider.Name == "sqlite";
        string[] names = ["r6_ring_a", "r6_ring_b"];
        foreach (var name in names)
        {
            if (sqlite) break;
            var table = (await Db.Provider.Introspector!.ReadTableAsync(Db, name, Db.Provider.GetDefaultSchema(Db.Config), default)).ValueOrThrow();
            foreach (var key in table?.ForeignKeys ?? [])
                (await Db.ExecuteSqlAsync($"ALTER TABLE {Sql.Identifier(name)} DROP CONSTRAINT {Sql.Identifier(key.Name)}")).ValueOrThrow();
        }
        foreach (var name in names) await DropAsync(name);
        CL.Data.Mapping.EntityMap[] maps = [Map<R6RingA>(), Map<R6RingB>()];

        // The offline script can run as written as well: both tables first, then the key that closes the ring.
        var script = (await Db.Schema.ScriptAsync(maps, SchemaSyncLevel.Safe)).ValueOrThrow();
        Assert.Equal(sqlite ? 2 : 3, script.Tables.Count);

        (await Db.Schema.SyncAsync(maps, new SchemaSyncOptions { Level = SchemaSyncLevel.Safe, Force = true })).ValueOrThrow();
        Assert.Empty((await Db.Schema.ScriptAsync(maps, SchemaSyncLevel.Full)).ValueOrThrow().Tables);   // both keys exist
        Assert.Equal(DataErrors.ForeignKeyViolationCode, (await Db.Repository<R6RingA>().InsertAsync(new R6RingA { Id = 1, OtherId = 99 })).Error!.Code);
        Assert.Equal(DataErrors.ForeignKeyViolationCode, (await Db.Repository<R6RingB>().InsertAsync(new R6RingB { Id = 1, OtherId = 99 })).Error!.Code);
    }

    [SkippableFact]
    public async Task Existing_rows_survive_new_required_columns_and_a_retyped_one()
    {
        RequireProvider();
        await FreshAsync<R6Before>();
        (await Db.Repository<R6Before>().InsertManyAsync([new() { Id = 1 }, new() { Id = 2, Number = 5 }])).ValueOrThrow();
        (await Db.Schema.SyncAsync<R6After>(new SchemaSyncOptions { Level = SchemaSyncLevel.Full, Force = true })).ValueOrThrow();
        var rows = (await Db.Query<R6After>().OrderBy(x => x.Id).ToListAsync()).ValueOrThrow();
        Assert.Equal(["", "5"], rows.Select(x => x.Number));
        Assert.All(rows, row =>
        {
            Assert.Empty(row.Data);
            Assert.Equal("{}", row.Json);
            Assert.Equal(TimeSpan.Zero, row.Span);
            Assert.Equal((DateTime.UnixEpoch, DateTimeOffset.UnixEpoch, new DateOnly(1970, 1, 1)), (row.At, row.Point, row.Day));
            Assert.Equal((TimeOnly.MinValue, 0m, Guid.Empty), (row.Clock, row.Price, row.Ref));
        });
        Assert.Empty((await Db.Schema.ScriptAsync([Map<R6After>()], SchemaSyncLevel.Full)).ValueOrThrow().Tables);
    }

    [SkippableFact]
    public async Task A_backup_with_null_binaries_is_restored()
    {
        RequireProvider();
        await FreshAsync<R6Blob>();
        (await Db.Repository<R6Blob>().InsertManyAsync([new() { Id = 1 }, new() { Id = 2, Data = [1, 2] }, new() { Id = 3 }])).ValueOrThrow();
        var root = Path.Combine(Path.GetTempPath(), "cl-data-r6-" + Guid.NewGuid().ToString("N"));
        try
        {
            (await Db.Backup.BackupAsync(root, ["r6_blobs"])).ValueOrThrow();
            (await Db.ExecuteSqlAsync($"DELETE FROM {Sql.Identifier("r6_blobs")}")).ValueOrThrow();
            (await Db.Backup.RestoreAsync(root)).ValueOrThrow();
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
        var rows = (await Db.Query<R6Blob>().OrderBy(x => x.Id).ToListAsync()).ValueOrThrow();
        Assert.Equal([null, "0102", null], rows.Select(x => x.Data is null ? null : Convert.ToHexString(x.Data)));
    }

    [SkippableFact]
    public async Task A_batch_statement_may_end_in_a_comment()
    {
        RequireProvider();
        var batch = Db.Batch();
        var first = batch.Sql<int>(SqlText.Raw("SELECT 1 -- note"), SqlIntent.Read);
        var second = batch.Sql<int>(SqlText.Raw("SELECT 2"), SqlIntent.Read);
        (await batch.ExecuteAsync()).ThrowIfFailure();
        Assert.Equal((1, 2), (Assert.Single(first.Value), Assert.Single(second.Value)));
    }

    [SkippableFact]
    public async Task A_locked_join_is_counted()
    {
        RequireProvider();
        await FreshAsync<R6Value>();
        await FreshAsync<R6Blob>();
        (await Db.Repository<R6Value>().InsertManyAsync([Row(1), Row(2), Row(3)])).ValueOrThrow();
        (await Db.Repository<R6Blob>().InsertManyAsync([new() { Id = 1 }, new() { Id = 2 }])).ValueOrThrow();
        await using var tx = (await Db.BeginTransactionAsync()).ValueOrThrow();
        Assert.Equal(2L, (await tx.Query<R6Value>().ForUpdate().Join<R6Blob, int>(x => x.Id, b => b.Id).CountAsync()).ValueOrThrow());
    }

    [SkippableFact]
    public async Task A_converted_value_typed_as_object_is_converted()
    {
        RequireProvider();
        ValueConverters.Register(new WrappedConverter());
        await FreshAsync<R6After>();
        (await Db.Repository<R6After>().InsertAsync(new R6After { Id = 1, Number = "x", At = Noon, Point = Noon })).ValueOrThrow();
        object value = new R6Wrapped("x");
        Assert.Equal(1L, (await Db.SqlScalarAsync<long>(
            $"SELECT COUNT(*) FROM {Sql.Identifier("r6_evolved")} WHERE {Sql.Identifier("Number")} = {value}")).ValueOrThrow());
    }

    [SkippableFact]
    public async Task A_migration_that_throws_a_cancellation_of_its_own_fails_with_a_result()
    {
        RequireProvider();
        var migration = new DelegateMigration("6.6.6", 1, "own timeout", (_, _) => throw new TaskCanceledException("http timeout"));
        Assert.Equal(DataErrors.MigrationFailedCode, (await Db.Migrations([migration]).MigrateAsync()).Error!.Code);
    }

    [SkippableFact]
    public async Task A_cancelled_bulk_insert_is_reported_as_cancelled()
    {
        RequireProvider();
        await FreshAsync<R6Blob>();
        using var cancel = new CancellationTokenSource();
        IEnumerable<R6Blob> Rows()
        {
            for (var i = 0; i < 2000; i++)
            {
                if (i == 1500) cancel.Cancel();
                yield return new R6Blob { Id = i };
            }
        }
        Assert.Equal(DataErrors.CancelledCode, (await Db.Bulk<R6Blob>().InsertAsync(Rows(), new BulkOptions { ChunkSize = 1000 }, cancel.Token)).Error!.Code);
    }

    [SkippableFact]
    public async Task A_lock_waits_for_any_timeout()
    {
        RequireProvider();
        Skip.IfNot(Db.Provider.Capabilities.AdvisoryLocks, "No advisory locks.");
        var held = (await Db.AcquireLockAsync("r6-forever", TimeSpan.Zero)).ValueOrThrow();
        var waiting = Db.AcquireLockAsync("r6-forever", TimeSpan.MaxValue).AsTask();
        await Task.Delay(300);
        Assert.False(waiting.IsCompleted);
        await held.DisposeAsync();
        await (await waiting.WaitAsync(TimeSpan.FromSeconds(30))).ValueOrThrow().DisposeAsync();

        // Names that differ only after the server's limit are different locks.
        var prefix = new string('x', 255);
        await using var one = (await Db.AcquireLockAsync(prefix + "1", TimeSpan.Zero)).ValueOrThrow();
        await using var two = (await Db.AcquireLockAsync(prefix + "2", TimeSpan.Zero)).ValueOrThrow();
    }

    [SkippableFact]
    public async Task Concurrent_first_uses_create_the_system_tables_once()
    {
        RequireProvider();
        var migrations = Db.Migrations([new DelegateMigration("6.6.7", 1, "never run", (_, _) => ValueTask.FromResult(Result.Success()))]);
        for (var round = 0; round < 5; round++)
        {
            await DropAsync("cl_data_migrations");
            var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(async () => await migrations.PendingAsync())));
            Assert.All(results, r => r.ValueOrThrow());
        }
    }

    [SkippableFact]
    public async Task A_damaged_bus_row_does_not_stop_later_invalidations()
    {
        RequireProvider();
        await using var publisher = new DatabaseCacheBus(Db);
        await using var subscriber = new DatabaseCacheBus(Db);
        List<string> received = [];
        subscriber.Subscribe(received.AddRange);
        await publisher.PublishAsync(["r6|start"]);
        (await subscriber.PollAsync()).ValueOrThrow();

        (await Db.ExecuteSqlAsync($"INSERT INTO {Sql.Identifier(DatabaseCacheBus.Table)} ({Sql.Identifier("node")}, {Sql.Identifier("tags")}, {Sql.Identifier("created_at")}) VALUES ({"r6-node:v2"}, {"%%%\nr6-fallback|*"}, {DateTimeOffset.UtcNow})")).ValueOrThrow();
        await publisher.PublishAsync(["r6|after"]);
        (await subscriber.PollAsync()).ValueOrThrow();
        Assert.Contains("r6-fallback|*", received);
        Assert.Contains("r6|after", received);

        // Too many tags for one row: the application's own tags stay exact and every connection is invalidated.
        var own = Enumerable.Range(0, 300).Select(i => $"own-tag-{i:0000}-{new string('t', 20)}").ToArray();
        await publisher.PublishAsync([.. own, "one|table:a", "one|entity:a:1", "two|table:b"]);
        (await subscriber.PollAsync()).ValueOrThrow();
        Assert.Empty(own.Except(received));
        Assert.Contains("one|*", received);
        Assert.Contains("two|*", received);
    }
}
