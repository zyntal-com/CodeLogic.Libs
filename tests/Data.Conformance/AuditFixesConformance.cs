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
    /// <summary>Optional text.</summary>
    [Column(Size = 40)] public string? Note { get; set; }
}

/// <summary>
/// Regression suite: restores that must notice an incomplete backup, work on a completed transaction, cursors that must
/// come back readable, and batches that must not show results of a failed run.
/// </summary>
public abstract class AuditFixesConformance(ProviderFixture fixture) : ConformanceSuite(fixture)
{
    private static readonly SchemaSyncOptions Forced = new() { Level = SchemaSyncLevel.Safe, Force = true };

    [SkippableFact]
    public async Task Soft_deletes_invalidate_stale_versions_in_every_write_path()
    {
        RequireProvider();
        var repo = Db.Repository<Product>();
        for (var mode = 0; mode < 3; mode++)
        {
            var row = (await repo.InsertAsync(new Product { Sku = "soft-" + mode, Name = "old" })).ValueOrThrow();
            var stale = (await repo.GetByIdAsync(row.Id)).ValueOrThrow()!;
            if (mode == 0) Assert.True((await repo.DeleteAsync(row)).ValueOrThrow());
            else if (mode == 1) Assert.True((await repo.DeleteByIdAsync(row.Id)).ValueOrThrow());
            else Assert.Equal(1, (await Db.Query<Product>().Where(p => p.Id == row.Id).DeleteAsync()).ValueOrThrow());
            stale.Name = "changed";
            Assert.Equal(DataErrors.ConcurrencyCode, (await repo.UpdateAsync(stale)).Error!.Code);
            Assert.Null((await repo.GetByIdAsync(row.Id)).ValueOrThrow());
        }
    }

    [SkippableFact]
    public async Task Both_setter_terminals_bind_the_column_converter()
    {
        RequireProvider();
        (await Db.Repository<Product>().InsertAsync(new Product { Sku = "converted", Name = "one" })).ValueOrThrow();
        var status = ProductStatus.Live;
        var q = Db.Query<Product>().AllRows();
        Assert.Equal(1, (await q.UpdateAsync(p => new Product { Status = status })).ValueOrThrow());
        Assert.Equal(1L, (await q.Where(p => p.Status == status).CountAsync()).ValueOrThrow());
        Assert.Equal(ProductStatus.Retired, Assert.Single((await q.UpdateAndGetAsync(p =>
            new Product { Status = ProductStatus.Retired })).ValueOrThrow()).Status);
        Assert.Equal(1L, (await q.Where(p => p.Status == ProductStatus.Retired).CountAsync()).ValueOrThrow());
    }

    [SkippableFact]
    public async Task Sqlite_json_contains_matches_typed_fragments_and_nested_object_subsets()
    {
        RequireProvider();
        Skip.If(Db.Provider.Name != "sqlite");
        await SeedAsync(new AuditItem { Id = 1, Label = """["blue",1,null,{"a":2,"b":3}]""" });
        try
        {
            foreach (var fragment in new[] { "\"blue\"", "1", "null", """{"a":2}""", """[1,"blue"]""" })
                Assert.Equal(1L, (await Db.Query<AuditItem>().Where(i => SqlFn.Json.Contains(i.Label, fragment)).CountAsync()).ValueOrThrow());
            Assert.Equal(0L, (await Db.Query<AuditItem>().Where(i => SqlFn.Json.Contains(i.Label, "\"1\"")).CountAsync()).ValueOrThrow());
            Assert.True((await Db.Query<AuditItem>().Where(i => SqlFn.Json.Contains(i.Label, "malformed")).CountAsync()).IsFailure);
            Assert.Equal(0L, (await Db.Query<AuditItem>().Where(i => SqlFn.Json.Contains(i.Note, "null")).CountAsync()).ValueOrThrow());
        }
        finally
        {
            (await Db.Admin.DropTableAsync("audit_items")).ThrowIfFailure();
        }
    }

    private sealed record JoinedRow(long Id);

    [SkippableFact]
    public async Task Failed_joined_insert_leaves_outer_transaction_committable_without_partial_parent()
    {
        RequireProvider();
        await SeedAsync();
        (await Db.Repository<ProductTag>().InsertAsync(new ProductTag { ProductId = 7, Tag = "exists" })).ValueOrThrow();
        var hierarchy = new CL.Data.Query.EntityHierarchy<JoinedRow>().Joined<AuditItem, ProductTag, long, JoinedRow>(
            p => (long)p.Id, d => d.ProductId, (p, d) => new JoinedRow(p.Id),
            row => new AuditItem { Id = (int)row.Id, Label = "parent" }, row => new ProductTag { Tag = "exists" },
            (detail, id) => detail.ProductId = id);
        await using var tx = (await Db.BeginTransactionAsync()).ValueOrThrow();
        (await tx.Repository<AuditItem>().InsertAsync(new AuditItem { Id = 1, Label = "keep" })).ValueOrThrow();
        Assert.True((await hierarchy.InsertAsync(tx.Db, new JoinedRow(7))).IsFailure);
        (await tx.CommitAsync()).ThrowIfFailure();
        Assert.Equal([1], (await Db.Query<AuditItem>().Select(r => r.Id).ToListAsync()).ValueOrThrow());
    }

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
        BackupTestFiles.RemoveHashes(directory);   // these tests edit the files to reach the checks behind the hash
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

    // ── Restore: header, identities, integer range ─────────────────────────

    [SkippableFact]
    public async Task Restore_refuses_a_rows_file_whose_header_leaves_columns_out()
    {
        RequireProvider();
        var (directory, rowsFile) = await BackupAsync();
        try
        {
            var lines = await File.ReadAllLinesAsync(rowsFile);

            // No columns at all: three "rows" that would insert nothing.
            await File.WriteAllLinesAsync(rowsFile, ["{\"columns\":[],\"types\":[]}", "[]", "[]", "[]"]);
            await AssertRefusedAsync(directory);

            // The key alone: the other values would be lost.
            await File.WriteAllLinesAsync(rowsFile, ["{\"columns\":[\"Id\"],\"types\":[\"i32\"]}", "[1]", "[2]", "[3]"]);
            await AssertRefusedAsync(directory);

            // The same column twice.
            await File.WriteAllLinesAsync(rowsFile, ["{\"columns\":[\"Id\",\"Id\"],\"types\":[\"i32\",\"i32\"]}", "[1,1]", "[2,2]", "[3,3]"]);
            await AssertRefusedAsync(directory);

            // A number outside the column's range is refused, not wrapped into another key.
            // (SQLite keeps every integer as 64 bits, so the value is in range there.)
            if (lines[0].Contains("\"i32\"", StringComparison.Ordinal))
            {
                await File.WriteAllLinesAsync(rowsFile, [lines[0], lines[1], lines[2], "[4294967299" + lines[3][2..]]);
                await AssertRefusedAsync(directory);
            }

            await File.WriteAllLinesAsync(rowsFile, lines);
            (await Db.Backup.RestoreAsync(directory)).ValueOrThrow();
            var restored = (await Db.Query<AuditItem>().ReadFrom(CL.Data.Routing.ReadPreference.Primary).OrderBy(a => a.Id).ToListAsync()).ValueOrThrow();
            Assert.Equal(["a", "b", "c"], restored.Select(a => a.Label));
            Assert.Equal([5, 5, 7], restored.Select(a => a.Rank));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
            (await Db.Admin.DropTableAsync("audit_items")).ThrowIfFailure();
        }
    }

    [SkippableFact]
    public async Task Restore_refuses_a_manifest_whose_table_names_disagree_or_repeat()
    {
        RequireProvider();
        var (directory, _) = await BackupAsync();
        try
        {
            var manifestPath = Path.Combine(directory, "manifest.json");
            var manifest = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(manifestPath))!;
            var tables = manifest["Tables"]?.AsArray() ?? manifest["tables"]!.AsArray();
            var entry = tables[0]!.AsObject();
            var tableKey = entry.ContainsKey("Table") ? "Table" : "table";

            var twice = System.Text.Json.Nodes.JsonNode.Parse(manifest.ToJsonString())!;
            var twiceTables = twice["Tables"]?.AsArray() ?? twice["tables"]!.AsArray();
            twiceTables.Add(twiceTables[0]!.DeepClone());
            await File.WriteAllTextAsync(manifestPath, twice.ToJsonString());
            await AssertRefusedAsync(directory);

            entry[tableKey] = "audit_other";   // drop and insert would go to another table than the one created
            await File.WriteAllTextAsync(manifestPath, manifest.ToJsonString());
            await AssertRefusedAsync(directory);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
            (await Db.Admin.DropTableAsync("audit_items")).ThrowIfFailure();
        }
    }

    // ── Paging and string predicates ───────────────────────────────────────

    [SkippableFact]
    public async Task Offset_paging_returns_a_validation_error_for_a_page_beyond_what_can_be_skipped()
    {
        RequireProvider();
        await SeedAsync(Three());
        try
        {
            Assert.Equal(DataErrors.ValidationCode, (await Db.Repository<AuditItem>().GetPagedAsync(1, int.MaxValue)).Error!.Code);
            Assert.Throws<ArgumentOutOfRangeException>(() => Db.Query<AuditItem>().GroupBy(i => i.Label).Take(-1));
            Assert.Throws<ArgumentOutOfRangeException>(() => Db.Query<AuditItem>().Join<AuditItem, int>(a => a.Id, b => b.Id).Skip(-1));
            foreach (var (page, size) in new[] { (1, int.MaxValue), (int.MaxValue, int.MaxValue), (65_537, 65_536), (3, 1_500_000_000) })
            {
                var paged = await Db.Query<AuditItem>().OrderBy(a => a.Id).ToPagedListAsync(page, size);
                Assert.True(paged.IsFailure, $"page {page}, size {size}");
                Assert.Equal(DataErrors.ValidationCode, paged.Error!.Code);
            }
            var last = (await Db.Query<AuditItem>().OrderBy(a => a.Id).ToPagedListAsync(2, 2)).ValueOrThrow();
            Assert.Equal([3], last.Items.Select(a => a.Id));
        }
        finally
        {
            (await Db.Admin.DropTableAsync("audit_items")).ThrowIfFailure();
        }
    }

    [SkippableFact]
    public async Task String_predicates_treat_null_as_empty_in_concatenation_and_tabs_and_line_breaks_as_blank()
    {
        RequireProvider();
        await SeedAsync(
            new AuditItem { Id = 1, Label = "null", Note = null },
            new AuditItem { Id = 2, Label = "tabs", Note = "\t\r\n \t" },
            new AuditItem { Id = 3, Label = "text", Note = " a\n" },
            new AuditItem { Id = 4, Label = "spaces", Note = "   " });
        try
        {
            var suffix = "x";
            var concatenated = (await Db.Query<AuditItem>().Where(a => a.Note + suffix == "x").Select(a => a.Id).ToListAsync()).ValueOrThrow();
            Assert.Contains(1, concatenated);
            Assert.DoesNotContain(3, concatenated);

            var joined = (await Db.Query<AuditItem>().Where(a => string.Concat(a.Label, a.Note) == "null").Select(a => a.Id).ToListAsync()).ValueOrThrow();
            Assert.Equal([1], joined);

            var blank = (await Db.Query<AuditItem>().Where(a => string.IsNullOrWhiteSpace(a.Note)).OrderBy(a => a.Id).Select(a => a.Id).ToListAsync()).ValueOrThrow();
            Assert.Equal([1, 2, 4], blank);
        }
        finally
        {
            (await Db.Admin.DropTableAsync("audit_items")).ThrowIfFailure();
        }
    }

    [SkippableFact]
    public async Task A_batch_refuses_a_primary_query_together_with_a_replica_only_query()
    {
        RequireProvider();
        await SeedAsync(Three());
        try
        {
            var batch = Db.Batch();
            batch.Count(Db.ReadFrom(CL.Data.Routing.ReadPreference.Primary).Query<AuditItem>());
            batch.Count(Db.ReadFrom(CL.Data.Routing.ReadPreference.ReplicaOnly).Query<AuditItem>());
            var ran = await batch.ExecuteAsync();
            Assert.True(ran.IsFailure);
            Assert.Equal(DataErrors.ValidationCode, ran.Error!.Code);
        }
        finally
        {
            (await Db.Admin.DropTableAsync("audit_items")).ThrowIfFailure();
        }
    }
}
