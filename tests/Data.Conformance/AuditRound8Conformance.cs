using System.Data.Common;
using CL.Data;
using CL.Data.Backup;
using CL.Data.Caching;
using CL.Data.Errors;
using CL.Data.Execution;
using CL.Data.Mapping;
using CL.Data.Pipeline;
using CL.Data.Query;
using CL.Data.Routing;
using CL.Data.Schema;
using CL.Data.Sql;
using CodeLogic.Core.Results;

namespace Data.Conformance;

/// <summary>A document: the base of a hierarchy whose rows share one key space, a counter and a retention column.</summary>
[Table(Name = "r8_docs")]
[Discriminator(nameof(Kind))]
[DerivedType<R8Memo>("memo")]
[DerivedType<R8Invoice>("invoice")]
public abstract class R8Doc
{
    /// <summary>Key.</summary>
    [Column(Primary = true)] public int Id { get; set; }
    /// <summary>Discriminator.</summary>
    [Column(Size = 16)] public string Kind { get; set; } = "";
    /// <summary>A counter.</summary>
    public int Views { get; set; }
    /// <summary>When it was filed.</summary>
    [RetainDays(30)] public DateTimeOffset FiledAt { get; set; }
}

/// <summary>A memo.</summary>
public sealed class R8Memo : R8Doc
{
    /// <summary>Text.</summary>
    [Column(Size = 50)] public string? Text { get; set; }
}

/// <summary>An invoice.</summary>
public sealed class R8Invoice : R8Doc
{
    /// <summary>Amount.</summary>
    public int Amount { get; set; }
}

/// <summary>A parent with a tracked collection.</summary>
[Table(Name = "r8_orders")]
public sealed class R8Order
{
    /// <summary>Key.</summary>
    [Column(Primary = true)] public int Id { get; set; }
    /// <summary>Name.</summary>
    [Column(Size = 50)] public string Name { get; set; } = "";
    /// <summary>Lines.</summary>
    [Ignore] public List<R8Line> Lines { get; set; } = [];
}

/// <summary>A child with a key of its own.</summary>
[Table(Name = "r8_lines")]
public sealed class R8Line
{
    /// <summary>Key.</summary>
    [Column(Primary = true)] public int Id { get; set; }
    /// <summary>The order.</summary>
    [ForeignKey<R8Order>(nameof(R8Order.Id))] public int OrderId { get; set; }
    /// <summary>Unique text.</summary>
    [Column(Size = 50, Unique = true)] public string Code { get; set; } = "";
}

/// <summary>Regression tests of the eighth audit round.</summary>
public abstract class AuditRound8Conformance(ProviderFixture fixture) : ConformanceSuite(fixture)
{
    internal static readonly Lazy<CollectionRelationship<R8Order, R8Line, int>> Lines = new(() =>
        NavigationMapping.HasMany<R8Order, R8Line, int>(o => o.Lines, o => o.Id, l => l.OrderId, (o, lines) => o.Lines = [.. lines]));

    private async Task FreshAsync<T>(string table)
    {
        (await Db.ExecuteSqlAsync($"DROP TABLE IF EXISTS {Sql.Identifier(table)}")).ValueOrThrow();
        (await Db.Schema.SyncAsync<T>(new SchemaSyncOptions { Level = SchemaSyncLevel.Safe, Force = true })).ValueOrThrow();
    }

    // ── Inheritance: writes and lookups by key stay inside the repository's type ──

    private async Task SeedDocsAsync()
    {
        await FreshAsync<R8Doc>("r8_docs");
        (await Db.Repository<R8Doc>().InsertManyAsync([
            new R8Memo { Id = 1, Text = "hello", FiledAt = DateTimeOffset.UtcNow },
            new R8Invoice { Id = 2, Amount = 7, FiledAt = DateTimeOffset.UtcNow }])).ValueOrThrow();
    }

    [SkippableFact]
    public async Task A_key_lookup_does_not_find_a_row_of_another_type()
    {
        RequireProvider();
        await SeedDocsAsync();
        Assert.Null((await Db.Repository<R8Memo>().GetByIdAsync(2)).ValueOrThrow());
        Assert.NotNull((await Db.Repository<R8Memo>().GetByIdAsync(1)).ValueOrThrow());
        Assert.IsType<R8Invoice>((await Db.Repository<R8Doc>().GetByIdAsync(2)).ValueOrThrow());
    }

    [SkippableFact]
    public async Task Writes_by_key_do_not_touch_a_row_of_another_type()
    {
        RequireProvider();
        await SeedDocsAsync();
        var memos = Db.Repository<R8Memo>();
        Assert.False((await memos.DeleteByIdAsync(2)).ValueOrThrow());
        Assert.False((await memos.IncrementAsync(2, m => m.Views)).ValueOrThrow());
        Assert.Equal(DataErrors.NotFoundCode, (await memos.UpdateAsync(new R8Memo { Id = 2, Text = "taken over" })).Error?.Code);
        Assert.False((await memos.DeleteAsync(new R8Memo { Id = 2 })).ValueOrThrow());

        var invoice = Assert.IsType<R8Invoice>((await Db.Repository<R8Doc>().GetByIdAsync(2)).ValueOrThrow());
        Assert.Equal((7, 0), (invoice.Amount, invoice.Views));
        Assert.True((await memos.IncrementAsync(1, m => m.Views)).ValueOrThrow());
        Assert.True((await memos.DeleteByIdAsync(1)).ValueOrThrow());
        Assert.True((await Db.Repository<R8Doc>().DeleteByIdAsync(2)).ValueOrThrow());
    }

    [SkippableFact]
    public async Task An_upsert_through_a_derived_type_does_not_overwrite_another_type()
    {
        RequireProvider();
        await SeedDocsAsync();
        var memos = Db.Repository<R8Memo>();
        var refused = await memos.UpsertManyAsync([new R8Memo { Id = 1, Text = "new" }, new R8Memo { Id = 2, Text = "taken over" }]);
        Assert.Equal(DataErrors.ConflictCode, refused.Error?.Code);
        Assert.Equal(7, Assert.IsType<R8Invoice>((await Db.Repository<R8Doc>().GetByIdAsync(2)).ValueOrThrow()).Amount);
        Assert.Equal("hello", (await memos.GetByIdAsync(1)).ValueOrThrow()!.Text);

        (await memos.UpsertManyAsync([new R8Memo { Id = 1, Text = "new" }, new R8Memo { Id = 3, Text = "third" }])).ValueOrThrow();
        Assert.Equal(["new", "third"], (await Db.Query<R8Memo>().OrderBy(m => m.Id).ToListAsync()).ValueOrThrow().Select(m => m.Text));
        Assert.Equal(InsertOutcome.Duplicate, (await memos.InsertIgnoreAsync(new R8Memo { Id = 2 })).ValueOrThrow());
    }

    [SkippableFact]
    public async Task Retention_of_a_derived_type_purges_only_its_rows()
    {
        RequireProvider();
        await FreshAsync<R8Doc>("r8_docs");
        var old = DateTimeOffset.UtcNow.AddDays(-90);
        (await Db.Repository<R8Doc>().InsertManyAsync([new R8Memo { Id = 1, FiledAt = old }, new R8Invoice { Id = 2, FiledAt = old }])).ValueOrThrow();
        Assert.Equal(1L, (await Db.Retention.PurgeAsync<R8Memo>()).ValueOrThrow());
        Assert.Equal(1L, (await Db.Query<R8Invoice>().CountAsync()).ValueOrThrow());
        Assert.Equal(1L, (await Db.Retention.PurgeAsync<R8Doc>()).ValueOrThrow());
    }

    // ── Unit of work ────────────────────────────────────────────────────────

    private async Task SeedOrdersAsync()
    {
        _ = Lines.Value;
        (await Db.ExecuteSqlAsync($"DROP TABLE IF EXISTS {Sql.Identifier("r8_lines")}")).ValueOrThrow();
        await FreshAsync<R8Order>("r8_orders");
        await FreshAsync<R8Line>("r8_lines");
        (await Db.Repository<R8Order>().InsertManyAsync([new R8Order { Id = 1, Name = "a" }, new R8Order { Id = 2, Name = "b" }])).ValueOrThrow();
        (await Db.Repository<R8Line>().InsertManyAsync([
            new R8Line { Id = 11, OrderId = 1, Code = "l11" }, new R8Line { Id = 12, OrderId = 1, Code = "l12" },
            new R8Line { Id = 21, OrderId = 2, Code = "l21" }])).ValueOrThrow();
    }

    private async Task<(DataUnitOfWork Work, R8Order A, R8Order B)> LoadAsync()
    {
        var work = Db.CreateUnitOfWork();
        var orders = (await work.Query<R8Order>().OrderBy(o => o.Id).Include(Lines.Value).ToListAsync()).ValueOrThrow();
        return (work, orders[0], orders[1]);
    }

    private async Task<string> StoredAsync() => string.Join(" ",
        (await Db.Query<R8Line>().OrderBy(l => l.Id).ToListAsync()).ValueOrThrow().Select(l => $"{l.Id}:{l.OrderId}"));

    [SkippableFact]
    public async Task A_foreign_key_set_after_a_saved_move_is_not_put_back()
    {
        RequireProvider();
        await SeedOrdersAsync();
        var (work, a, b) = await LoadAsync();
        var line = a.Lines.Single(l => l.Id == 11);
        a.Lines.Remove(line);
        b.Lines.Add(line);
        (await work.SaveChangesAsync()).ValueOrThrow();
        Assert.Equal("11:2 12:1 21:2", await StoredAsync());

        line.OrderId = 1;
        (await work.SaveChangesAsync()).ValueOrThrow();
        Assert.Equal("11:1 12:1 21:2", await StoredAsync());
    }

    [SkippableFact]
    public async Task A_move_taken_back_after_a_failed_save_is_not_saved()
    {
        RequireProvider();
        await SeedOrdersAsync();
        var (work, a, b) = await LoadAsync();
        var line = a.Lines.Single(l => l.Id == 11);
        a.Lines.Remove(line);
        b.Lines.Add(line);
        var other = b.Lines.Single(l => l.Id == 21);
        other.Code = "l12";   // taken
        Assert.Equal(DataErrors.DuplicateKeyCode, (await work.SaveChangesAsync()).Error?.Code);

        other.Code = "fine";
        b.Lines.Remove(line);
        a.Lines.Add(line);
        (await work.SaveChangesAsync()).ValueOrThrow();
        Assert.Equal("11:1 12:1 21:2", await StoredAsync());
    }

    [SkippableFact]
    public async Task Removing_a_parent_also_deletes_the_children_removed_from_it_before()
    {
        RequireProvider();
        await SeedOrdersAsync();
        var (work, a, _) = await LoadAsync();
        a.Lines.RemoveAll(l => l.Id == 11);
        work.Remove(a).ThrowIfFailure();
        (await work.SaveChangesAsync()).ValueOrThrow();
        Assert.Equal("21:2", await StoredAsync());
    }

    [SkippableTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Children_moved_from_a_parent_survive_its_removal(bool throughTheList)
    {
        RequireProvider();
        await SeedOrdersAsync();
        var (work, a, b) = await LoadAsync();
        if (throughTheList) b.Lines.AddRange(a.Lines);   // still in the old parent's list too
        else foreach (var line in a.Lines) line.OrderId = 2;
        work.Remove(a).ThrowIfFailure();
        (await work.SaveChangesAsync()).ValueOrThrow();   // the foreign key only allows it in the right order
        Assert.Equal("11:2 12:2 21:2", await StoredAsync());
        Assert.Null((await Db.Repository<R8Order>().GetByIdAsync(1)).ValueOrThrow());
    }

    [SkippableFact]
    public async Task New_rows_of_one_type_are_inserted_together()
    {
        RequireProvider();
        await SeedOrdersAsync();
        var counter = new CountInserts();
        await using var db = Fixture.CreateDatabase(new DatabaseOptions { Interceptors = [counter] });
        var work = db.CreateUnitOfWork();
        var order = new R8Order { Id = 5, Name = "e", Lines = [.. Enumerable.Range(0, 40).Select(i => new R8Line { Id = 500 + i, Code = "n" + i })] };
        work.AddGraph(order).ValueOrThrow();
        Assert.Equal(41, (await work.SaveChangesAsync()).ValueOrThrow());
        Assert.Equal(2, counter.Count);
        Assert.Equal(40L, (await Db.Query<R8Line>().Where(l => l.OrderId == 5).CountAsync()).ValueOrThrow());

        // A duplicate among them fails the save as a whole, with the code a single insert has.
        work.AddGraph(new R8Order { Id = 6, Lines = [new R8Line { Id = 600, Code = "ok" }, new R8Line { Id = 601, Code = "n1" }] }).ValueOrThrow();
        Assert.Equal(DataErrors.DuplicateKeyCode, (await work.SaveChangesAsync()).Error?.Code);
        Assert.Null((await Db.Repository<R8Order>().GetByIdAsync(6)).ValueOrThrow());
    }

    private sealed class CountInserts : IDataInterceptor
    {
        public int Count { get; private set; }

        public ValueTask<Error?> OnExecutingAsync(CommandContext context)
        {
            if (context.Operation == "insert") Count++;
            return ValueTask.FromResult<Error?>(null);
        }
    }

    [SkippableFact]
    public async Task A_child_given_another_parents_key_is_moved_not_deleted()
    {
        RequireProvider();
        await SeedOrdersAsync();
        var (work, a, _) = await LoadAsync();
        var line = a.Lines.Single(l => l.Id == 11);
        line.OrderId = 2;
        a.Lines.Remove(line);
        (await work.SaveChangesAsync()).ValueOrThrow();
        Assert.Equal("11:2 12:1 21:2", await StoredAsync());
    }

    [SkippableFact]
    public async Task Including_a_collection_again_keeps_its_unsaved_changes()
    {
        RequireProvider();
        await SeedOrdersAsync();
        var (work, a, b) = await LoadAsync();
        a.Lines.RemoveAll(l => l.Id == 11);
        a.Lines.Add(new R8Line { Id = 13, Code = "l13" });
        (await Db.Repository<R8Line>().InsertAsync(new R8Line { Id = 22, OrderId = 2, Code = "l22" })).ValueOrThrow();

        (await work.Query<R8Order>().Include(Lines.Value).ToListAsync()).ValueOrThrow();
        Assert.Equal([12, 13], a.Lines.Select(l => l.Id).Order());
        Assert.Equal([21, 22], b.Lines.Select(l => l.Id).Order());   // unchanged here: refreshed
        (await work.SaveChangesAsync()).ValueOrThrow();
        Assert.Equal("12:1 13:1 21:2 22:2", await StoredAsync());
    }

    [SkippableFact]
    public async Task A_batch_tracks_the_entities_of_a_tracked_query()
    {
        RequireProvider();
        await SeedOrdersAsync();
        var work = Db.CreateUnitOfWork();
        var batch = Db.Batch();
        var orders = batch.Add(work.Query<R8Order>().OrderBy(o => o.Id));
        (await batch.ExecuteAsync()).ThrowIfFailure();
        orders.Value[0].Name = "edited";
        Assert.Equal(1, (await work.SaveChangesAsync()).ValueOrThrow());
        Assert.Equal("edited", (await Db.Repository<R8Order>().GetByIdAsync(1)).ValueOrThrow()!.Name);
    }

    // ── A failure outside the command pipeline is noted on the transaction ──

    private async Task CommitTellsTheTruthAsync(Func<DataTransaction, Task> failing)
    {
        await SeedOrdersAsync();
        var tx = (await Db.BeginTransactionAsync()).ValueOrThrow();
        await using (tx)
        {
            (await tx.Repository<R8Order>().InsertAsync(new R8Order { Id = 3, Name = "c" })).ValueOrThrow();
            await failing(tx);
            var committed = await tx.CommitAsync();
            if (committed.IsFailure) await tx.RollbackAsync();
            // What a successful commit stands for: the row is there.
            Assert.Equal(committed.IsSuccess, (await Db.Repository<R8Order>().GetByIdAsync(3)).ValueOrThrow() is not null);
        }
    }

    [SkippableFact]
    public async Task A_commit_after_a_failed_stream_tells_the_truth()
    {
        RequireProvider();
        await CommitTellsTheTruthAsync(async tx =>
        {
            try
            {
                await foreach (var _ in tx.Query<R8Order>().Where(o => 10 / (o.Id - 1) > 0).AsAsyncEnumerable()) { }
            }
            catch (DataQueryException) { /* division by zero: an error on PostgreSQL and SQL Server */ }
        });
    }

    [SkippableFact]
    public async Task A_commit_after_a_failed_bulk_copy_tells_the_truth()
    {
        RequireProvider();
        await CommitTellsTheTruthAsync(async tx =>
            Assert.True((await tx.Db.Bulk<R8Order>().InsertAsync([new R8Order { Id = 1, Name = "taken" }])).IsFailure));
    }

    [SkippableFact]
    public async Task A_commit_after_failed_work_on_the_raw_connection_tells_the_truth()
    {
        RequireProvider();
        await CommitTellsTheTruthAsync(async tx =>
            Assert.True((await tx.Db.WithConnectionAsync(async (connection, transaction, ct) =>
            {
                await using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = "SELECT * FROM r8_no_such_table";
                return await command.ExecuteNonQueryAsync(ct);
            })).IsFailure));
    }

    // ── Cache and restore ───────────────────────────────────────────────────

    [SkippableFact]
    public async Task Reads_after_a_write_token_do_not_come_from_the_cache()
    {
        RequireProvider();
        await SeedOrdersAsync();
        await using var db = Fixture.CreateDatabase(new DatabaseOptions { Cache = new DataCache(new() { EntityCache = true }) });
        async Task<string> NameAsync(Database view) =>
            (await view.Query<R8Order>().Where(o => o.Id == 1).WithCache().FirstOrDefaultAsync()).ValueOrThrow()!.Name
            + (await view.Repository<R8Order>().GetByIdAsync(1)).ValueOrThrow()!.Name;
        Assert.Equal("aa", await NameAsync(db));
        (await Db.Repository<R8Order>().UpdateAsync(new R8Order { Id = 1, Name = "z" })).ValueOrThrow();   // another instance
        Assert.Equal("aa", await NameAsync(db));   // cached, as asked for
        Assert.Equal("zz", await NameAsync(db.ReadAfter(new WriteToken("token"))));
    }

    /// <summary>Rewrites a file when the first DROP or CREATE of a restore runs, after the restore checked the file.</summary>
    private sealed class SwapFile(string file) : IDataInterceptor
    {
        private bool _done;

        public ValueTask<Error?> OnExecutingAsync(CommandContext context)
        {
            if (!_done && context.Spec.Sql.StartsWith("CREATE TABLE", StringComparison.OrdinalIgnoreCase))
            {
                _done = true;
                File.WriteAllText(file, File.ReadAllText(file).Replace("l11", "bad", StringComparison.Ordinal));
            }
            return ValueTask.FromResult<Error?>(null);
        }
    }

    [SkippableFact]
    public async Task A_rows_file_changed_during_a_signed_restore_is_refused()
    {
        RequireProvider();
        await SeedOrdersAsync();
        var directory = Path.Combine(Path.GetTempPath(), "cl-r8-" + Guid.NewGuid().ToString("N"));
        try
        {
            var options = new BackupOptions { SigningKey = new byte[32] };
            var manifest = (await Db.Backup.BackupAsync(directory, options, ["r8_lines"])).ValueOrThrow();
            await using var db = Fixture.CreateDatabase(new DatabaseOptions { Interceptors = [new SwapFile(Path.Combine(directory, manifest.Tables[0].File))] });
            var restored = await db.Backup.RestoreAsync(directory, options);
            Assert.Equal(DataErrors.ValidationCode, restored.Error?.Code);
            Assert.Equal("l11", (await Db.Repository<R8Line>().GetByIdAsync(11)).ValueOrThrow()!.Code);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }
}
