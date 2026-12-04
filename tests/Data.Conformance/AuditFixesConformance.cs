using CL.Data;
using CL.Data.Errors;
using CL.Data.Execution;
using CL.Data.Schema;
using CL.Data.Sql;
using CodeLogic.Core.Results;

namespace Data.Conformance;

/// <summary>A small table of its own for the audit regression tests.</summary>
[Table(Name = "audit_items")]
public sealed class AuditItem
{
    /// <summary>Key.</summary>
    [Column(Primary = true)] public int Id { get; set; }
    /// <summary>Sort text (may hold control characters).</summary>
    [Column(Size = 40)] public string Label { get; set; } = "";
    /// <summary>A non-key sort value.</summary>
    public int Rank { get; set; }
}

/// <summary>
/// Regression suite: restores that must notice an incomplete backup, work on a completed transaction, cursors that must
/// come back readable, and batches that must not show results of a failed run.
/// </summary>
public abstract class AuditFixesConformance(ProviderFixture fixture) : ConformanceSuite(fixture)
{
    private static readonly SchemaSyncOptions Forced = new() { Level = SchemaSyncLevel.Safe, Force = true };

    private static string TempDirectory() => Path.Combine(Path.GetTempPath(), "cl-data-audit-" + Guid.NewGuid().ToString("N")[..8]);

    private async Task SeedAsync(params AuditItem[] items)
    {
        (await Db.Admin.DropTableAsync("audit_items")).ThrowIfFailure();
        (await Db.Schema.SyncAsync<AuditItem>(Forced)).ValueOrThrow();
        if (items.Length > 0) (await Db.Repository<AuditItem>().InsertManyAsync(items)).ValueOrThrow();
    }

    private async Task<long> CountAsync() => (await Db.Query<AuditItem>().ReadFrom(CL.Data.Routing.ReadPreference.Primary).CountAsync()).ValueOrThrow();

    private static AuditItem[] Three() =>
        [new() { Id = 1, Label = "a", Rank = 5 }, new() { Id = 2, Label = "b", Rank = 5 }, new() { Id = 3, Label = "c", Rank = 7 }];

    // ── Restore ─────────────────────────────────────────────────────────────

    private async Task<(string Directory, string RowsFile)> BackupAsync()
    {
        await SeedAsync(Three());
        var directory = TempDirectory();
        var manifest = (await Db.Backup.BackupAsync(directory, ["audit_items"])).ValueOrThrow();
        return (directory, Path.Combine(directory, manifest.Tables[0].File));
    }

    private async Task AssertRefusedAsync(string directory)
    {
        var restored = await Db.Backup.RestoreAsync(directory);
        Assert.True(restored.IsFailure);
        Assert.Equal(DataErrors.ValidationCode, restored.Error!.Code);
        Assert.Equal(3L, await CountAsync());   // the table is as it was
    }

    [SkippableFact]
    public async Task Restore_refuses_a_rows_file_that_ends_early_or_has_rows_of_the_wrong_width()
    {
        RequireProvider();
        var (directory, rowsFile) = await BackupAsync();
        try
        {
            var lines = await File.ReadAllLinesAsync(rowsFile);
            Assert.Equal(4, lines.Length);   // header and three rows

            await File.WriteAllLinesAsync(rowsFile, lines[..3]);                         // ends cleanly one row early
            await AssertRefusedAsync(directory);

            Assert.StartsWith("[3,", lines[3]);
            await File.WriteAllLinesAsync(rowsFile, [.. lines, "[4" + lines[3][2..]]);   // one row too many
            await AssertRefusedAsync(directory);

            await File.WriteAllLinesAsync(rowsFile, [lines[0], lines[1], lines[2], "[3]"]);                  // a short row
            await AssertRefusedAsync(directory);

            await File.WriteAllLinesAsync(rowsFile, [lines[0], lines[1], lines[2], lines[3][..^1] + ",1]"]);  // a long row
            await AssertRefusedAsync(directory);

            await File.WriteAllLinesAsync(rowsFile, lines);                              // the real file still restores
            (await Db.Backup.RestoreAsync(directory)).ValueOrThrow();
            Assert.Equal(3L, await CountAsync());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
            (await Db.Admin.DropTableAsync("audit_items")).ThrowIfFailure();
        }
    }

    [SkippableFact]
    public async Task Restore_returns_a_validation_error_for_a_broken_manifest_or_a_rows_file_outside_the_directory()
    {
        RequireProvider();
        var (directory, rowsFile) = await BackupAsync();
        try
        {
            var manifestPath = Path.Combine(directory, "manifest.json");
            var manifest = await File.ReadAllTextAsync(manifestPath);

            await File.WriteAllTextAsync(manifestPath, manifest[..(manifest.Length / 2)]);   // cut short
            await AssertRefusedAsync(directory);

            var name = Path.GetFileName(rowsFile);
            Directory.CreateDirectory(Path.Combine(directory, "sub"));
            File.Copy(rowsFile, Path.Combine(directory, "sub", name));
            await File.WriteAllTextAsync(manifestPath, manifest.Replace(name, "sub/" + name, StringComparison.Ordinal));
            await AssertRefusedAsync(directory);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
            (await Db.Admin.DropTableAsync("audit_items")).ThrowIfFailure();
        }
    }

    // ── Completed transactions ──────────────────────────────────────────────

    [SkippableTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_completed_transaction_does_not_hand_out_its_connection(bool commit)
    {
        RequireProvider();
        await SeedAsync(Three());
        try
        {
            var tx = (await Db.BeginTransactionAsync()).ValueOrThrow();
            await using var _ = tx;
            if (commit) (await tx.CommitAsync()).ThrowIfFailure();
            else (await tx.RollbackAsync()).ThrowIfFailure();

            var rows = Enumerable.Range(10, 5).Select(i => new AuditItem { Id = i, Label = "late", Rank = i }).ToArray();
            var bulk = await tx.Db.Bulk<AuditItem>().InsertAsync(rows);
            Assert.True(bulk.IsFailure);

            var calls = 0;
            var raw = await tx.Db.WithConnectionAsync((_, _, _) =>
            {
                calls++;
                return ValueTask.FromResult(0);
            });
            Assert.True(raw.IsFailure);
            Assert.Equal(DataErrors.ValidationCode, raw.Error!.Code);
            Assert.Equal(0, calls);

            await Assert.ThrowsAsync<DataQueryException>(async () =>
            {
                await foreach (var item in tx.Db.Query<AuditItem>().AsAsyncEnumerable()) GC.KeepAlive(item);
            });

            Assert.Equal(3L, await CountAsync());
        }
        finally
        {
            (await Db.Admin.DropTableAsync("audit_items")).ThrowIfFailure();
        }
    }

    // ── Cursors ─────────────────────────────────────────────────────────────

    [SkippableFact]
    public async Task Cursor_paging_reads_every_row_once_when_sort_text_holds_the_separator_character()
    {
        RequireProvider();
        await SeedAsync(Enumerable.Range(1, 7).Select(i => new AuditItem { Id = i, Label = i % 2 == 0 ? "x\u001fy" : "x\u001f", Rank = i % 3 }).ToArray());
        try
        {
            List<int> seen = [];
            string? after = null;
            do
            {
                var page = (await Db.Query<AuditItem>().OrderBy(a => a.Label).ThenByDescending(a => a.Rank).ToCursorPageAsync(2, after)).ValueOrThrow();
                seen.AddRange(page.Items.Select(a => a.Id));
                after = page.NextCursor;
            }
            while (after is not null);
            Assert.Equal(Enumerable.Range(1, 7), seen.Order());
            Assert.Equal(7, seen.Count);
        }
        finally
        {
            (await Db.Admin.DropTableAsync("audit_items")).ThrowIfFailure();
        }
    }

    [SkippableFact]
    public async Task Cursor_paging_refuses_a_sort_column_that_is_excluded_from_the_result()
    {
        RequireProvider();
        await SeedAsync(Three());
        try
        {
            var excluded = await Db.Query<AuditItem>().Exclude(a => a.Rank).OrderBy(a => a.Rank).ToCursorPageAsync(2);
            Assert.True(excluded.IsFailure);
            Assert.Equal(DataErrors.ValidationCode, excluded.Error!.Code);

            // Excluding a column the query does not sort by is fine.
            var page = (await Db.Query<AuditItem>().Exclude(a => a.Label).OrderBy(a => a.Rank).ToCursorPageAsync(2)).ValueOrThrow();
            Assert.Equal(2, page.Items.Count);
            Assert.NotNull(page.NextCursor);
        }
        finally
        {
            (await Db.Admin.DropTableAsync("audit_items")).ThrowIfFailure();
        }
    }

    // ── Batches ─────────────────────────────────────────────────────────────

    [SkippableFact]
    public async Task A_failed_batch_shows_no_results_also_not_those_of_an_earlier_run()
    {
        RequireProvider();
        await SeedAsync(Three());
        var batch = Db.Batch();
        var items = batch.Add(Db.Query<AuditItem>().OrderBy(a => a.Id));
        var count = batch.Count(Db.Query<AuditItem>());
        (await batch.ExecuteAsync()).ThrowIfFailure();
        Assert.Equal(3, items.Value.Count);
        Assert.Equal(3L, count.Value);

        (await Db.Admin.DropTableAsync("audit_items")).ThrowIfFailure();   // the same batch now fails
        Assert.True((await batch.ExecuteAsync()).IsFailure);
        Assert.Throws<InvalidOperationException>(() => items.Value);
        Assert.Throws<InvalidOperationException>(() => count.Value);
    }

    [SkippableFact]
    public async Task A_batch_refuses_queries_of_another_transaction()
    {
        RequireProvider();
        await SeedAsync(Three());
        try
        {
            var tx = (await Db.BeginTransactionAsync()).ValueOrThrow();
            await using var _ = tx;

            var outside = Db.Batch();
            outside.Add(tx.Db.Query<AuditItem>());
            var refused = await outside.ExecuteAsync();
            Assert.True(refused.IsFailure);
            Assert.Equal(DataErrors.ValidationCode, refused.Error!.Code);

            var inside = tx.Db.Batch();
            inside.Count(Db.Query<AuditItem>());
            Assert.Equal(DataErrors.ValidationCode, (await inside.ExecuteAsync()).Error!.Code);

            // Views of the same database (another tenant, another read preference) share the batch's connection.
            var same = tx.Db.Batch();
            var counted = same.Count(tx.Db.ReadFrom(CL.Data.Routing.ReadPreference.Primary).Query<AuditItem>());
            (await same.ExecuteAsync()).ThrowIfFailure();
            Assert.Equal(3L, counted.Value);
            (await tx.RollbackAsync()).ThrowIfFailure();
        }
        finally
        {
            (await Db.Admin.DropTableAsync("audit_items")).ThrowIfFailure();
        }
    }
}
