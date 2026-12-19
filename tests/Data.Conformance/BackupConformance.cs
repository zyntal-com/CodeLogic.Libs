using CL.Data.Backup;
using CL.Data.Errors;
using CL.Data.Mapping;
using CL.Data.Schema;
using CL.Data.Sql;
using CodeLogic.Core.Results;

namespace Data.Conformance;

/// <summary>Logical backup and restore, SQLite snapshots, and backup before destructive schema changes.</summary>
public abstract class BackupConformance(ProviderFixture fixture) : ConformanceSuite(fixture)
{
    private static IReadOnlyList<EntityMap> Maps =>
    [
        EntityAccessorRegistry.Get<SchemaParent>().ValueOrThrow().Map,
        EntityAccessorRegistry.Get<SchemaChild>().ValueOrThrow().Map,
    ];

    private static string TempDirectory() => Path.Combine(Path.GetTempPath(), "cl-data-backup-" + Guid.NewGuid().ToString("N")[..8]);

    [SkippableTheory]
    [InlineData("mysql", "CREATE FULLTEXT INDEX audit_fulltext ON audit_native (label)")]
    [InlineData("postgresql", "ALTER TABLE audit_native ENABLE ROW LEVEL SECURITY")]
    [InlineData("postgresql", "CREATE UNIQUE INDEX audit_partial ON audit_native (v) WHERE v > 0")]
    [InlineData("sqlserver", "CREATE UNIQUE INDEX audit_partial ON audit_native (v) WHERE v > 0")]
    [InlineData("postgresql", "CREATE UNIQUE INDEX audit_expr ON audit_native (lower(label))")]
    [InlineData("postgresql", "CREATE UNIQUE INDEX audit_expr ON audit_native (v, lower(label))")]
    [InlineData("sqlite", "CREATE UNIQUE INDEX audit_expr ON audit_native (lower(label))")]
    [InlineData("sqlite", "CREATE UNIQUE INDEX audit_expr ON audit_native (v, lower(label))")]
    [InlineData("mysql", "CREATE UNIQUE INDEX audit_expr ON audit_native ((lower(label)))")]
    [InlineData("mysql", "CREATE UNIQUE INDEX audit_expr ON audit_native (v, (lower(label)))")]
    [InlineData("mysql", "CREATE INDEX audit_prefix ON audit_native (label(3))")]
    public async Task Native_features_refuse_backup_and_preserve_existing_restore_targets(string provider, string ddl)
    {
        RequireProvider();
        Skip.If(Db.Provider.Name != provider);
        var directory = TempDirectory();
        var second = TempDirectory();
        try
        {
            (await Db.ExecuteSqlAsync($"CREATE TABLE audit_native (v INT, label VARCHAR(50))")).ValueOrThrow();
            (await Db.Backup.BackupAsync(directory, ["audit_native"])).ValueOrThrow();
            (await Db.ExecuteSqlAsync(SqlText.Raw(ddl))).ValueOrThrow();
            (await Db.ExecuteSqlAsync($"INSERT INTO audit_native (v) VALUES (9)")).ValueOrThrow();
            var backup = await Db.Backup.BackupAsync(second, ["audit_native"]);
            Assert.Equal(DataErrors.UnsupportedCode, backup.Error?.Code);
            var restore = await Db.Backup.RestoreAsync(directory);
            Assert.Equal(DataErrors.UnsupportedCode, restore.Error?.Code);
            Assert.Equal(9, (await Db.SqlScalarAsync<int>($"SELECT v FROM audit_native")).ValueOrThrow());
        }
        finally
        {
            (await Db.ExecuteSqlAsync($"DROP TABLE IF EXISTS audit_native")).ValueOrThrow();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
            if (Directory.Exists(second)) Directory.Delete(second, true);
        }
    }

    [SkippableTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Sqlserver_identity_resumes_after_the_last_issued_value(bool empty)
    {
        RequireProvider();
        Skip.If(Db.Provider.Name != "sqlserver");
        var directory = TempDirectory();
        try
        {
            (await Db.ExecuteSqlAsync($"CREATE TABLE audit_identity (id INT IDENTITY(1000,10) PRIMARY KEY, label INT)")).ValueOrThrow();
            (await Db.ExecuteSqlAsync($"INSERT INTO audit_identity (label) VALUES (1), (2), (3)")).ValueOrThrow();
            (await Db.ExecuteSqlAsync($"DELETE FROM audit_identity WHERE id >= {(empty ? 1000 : 1020)}")).ValueOrThrow();
            (await Db.Backup.BackupAsync(directory, ["audit_identity"])).ValueOrThrow();
            (await Db.Backup.RestoreAsync(directory)).ValueOrThrow();
            if (empty)
            {
                var second = Path.Combine(directory, "second");
                (await Db.Backup.BackupAsync(second, ["audit_identity"])).ValueOrThrow();
                (await Db.Backup.RestoreAsync(second)).ValueOrThrow();
            }
            (await Db.ExecuteSqlAsync($"INSERT INTO audit_identity (label) VALUES (4)")).ValueOrThrow();
            Assert.Equal(1030, (await Db.SqlScalarAsync<int>($"SELECT id FROM audit_identity WHERE label = 4")).ValueOrThrow());
        }
        finally
        {
            (await Db.ExecuteSqlAsync($"DROP TABLE IF EXISTS audit_identity")).ValueOrThrow();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [SkippableFact]
    public async Task Postgresql_restores_table_storage_options()
    {
        RequireProvider();
        Skip.If(Db.Provider.Name != "postgresql");
        var directory = TempDirectory();
        try
        {
            var space = Environment.GetEnvironmentVariable("CL_DATA_TEST_TABLESPACE");
            var suffix = string.IsNullOrEmpty(space) ? "" : " TABLESPACE " + Db.Provider.Dialect.QuoteIdentifier(space);
            (await Db.ExecuteSqlAsync(SqlText.Raw("CREATE UNLOGGED TABLE audit_storage (id INT PRIMARY KEY) WITH (fillfactor=72)" + suffix))).ValueOrThrow();
            (await Db.Backup.BackupAsync(directory, ["audit_storage"])).ValueOrThrow();
            (await Db.Backup.RestoreAsync(directory)).ValueOrThrow();
            var restored = (await Db.Provider.Introspector!.ReadTableAsync(Db, "audit_storage")).ValueOrThrow()!;
            Assert.Equal("true", restored.Options["unlogged"]);
            Assert.Equal("72", restored.Options["fillfactor"]);
            if (!string.IsNullOrEmpty(space)) Assert.Equal(space, restored.Options["tablespace"]);
        }
        finally
        {
            (await Db.ExecuteSqlAsync($"DROP TABLE IF EXISTS audit_storage")).ValueOrThrow();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [SkippableFact]
    public async Task Sqlite_preserves_foreign_keys_sharing_a_local_column()
    {
        RequireProvider();
        Skip.If(Db.Provider.Name != "sqlite");
        var directory = TempDirectory();
        try
        {
            (await Db.ExecuteSqlAsync($"CREATE TABLE audit_parent_a (id INTEGER PRIMARY KEY)")).ValueOrThrow();
            (await Db.ExecuteSqlAsync($"CREATE TABLE audit_parent_b (id INTEGER PRIMARY KEY)")).ValueOrThrow();
            (await Db.ExecuteSqlAsync($"CREATE TABLE audit_child (id INTEGER, CONSTRAINT fk_a FOREIGN KEY(id) REFERENCES audit_parent_a(id), CONSTRAINT fk_b FOREIGN KEY(id) REFERENCES audit_parent_b(id))")).ValueOrThrow();
            (await Db.Backup.BackupAsync(directory, ["audit_child", "audit_parent_a", "audit_parent_b"])).ValueOrThrow();
            (await Db.Backup.RestoreAsync(directory)).ValueOrThrow();
            var keys = (await Db.Provider.Introspector!.ReadTableAsync(Db, "audit_child")).ValueOrThrow()!.ForeignKeys;
            Assert.Equal([("fk_a", "audit_parent_a"), ("fk_b", "audit_parent_b")], keys.OrderBy(f => f.Name).Select(f => (f.Name, f.ReferencedTable)));
        }
        finally
        {
            foreach (var table in new[] { "audit_child", "audit_parent_a", "audit_parent_b" })
                (await Db.Admin.DropTableAsync(table)).ThrowIfFailure();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [SkippableFact]
    public async Task Backup_reads_rows_from_the_callers_transaction()
    {
        RequireProvider();
        var directory = TempDirectory();
        try
        {
            (await Db.ExecuteSqlAsync($"CREATE TABLE audit_backup_tx (id INT PRIMARY KEY)")).ValueOrThrow();
            await using var tx = (await Db.BeginTransactionAsync()).ValueOrThrow();
            (await tx.Db.ExecuteSqlAsync($"INSERT INTO audit_backup_tx VALUES (7)")).ValueOrThrow();
            var backup = (await tx.Db.Backup.BackupAsync(directory, ["audit_backup_tx"])).ValueOrThrow();
            Assert.Equal(1, Assert.Single(backup.Tables).Rows);
            (await tx.RollbackAsync()).ThrowIfFailure();
            Assert.Equal(0, (await Db.SqlScalarAsync<int>($"SELECT COUNT(*) FROM audit_backup_tx")).ValueOrThrow());
            (await Db.Backup.RestoreAsync(directory)).ValueOrThrow();
            Assert.Equal(7, (await Db.SqlScalarAsync<int>($"SELECT id FROM audit_backup_tx")).ValueOrThrow());
        }
        finally
        {
            (await Db.ExecuteSqlAsync($"DROP TABLE IF EXISTS audit_backup_tx")).ValueOrThrow();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [SkippableFact]
    public async Task Self_referencing_table_round_trips_whatever_the_row_order()
    {
        RequireProvider();
        var directory = TempDirectory();
        try
        {
            (await Db.ExecuteSqlAsync($"CREATE TABLE audit_tree (id INT PRIMARY KEY, parent_id INT NULL, CONSTRAINT fk_audit_tree FOREIGN KEY (parent_id) REFERENCES audit_tree (id))")).ValueOrThrow();
            // The child has the lower key, so a backup ordered by key writes it before its parent.
            (await Db.ExecuteSqlAsync($"INSERT INTO audit_tree VALUES (2, NULL)")).ValueOrThrow();
            (await Db.ExecuteSqlAsync($"INSERT INTO audit_tree VALUES (1, 2)")).ValueOrThrow();
            (await Db.Backup.BackupAsync(directory, ["audit_tree"])).ValueOrThrow();
            // A backup holds every row in plain text: its files are for the account that wrote them.
            if (!OperatingSystem.IsWindows())
                Assert.All(Directory.GetFiles(directory), file => Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file)));
            (await Db.ExecuteSqlAsync($"DELETE FROM audit_tree WHERE id = 1")).ValueOrThrow();

            (await Db.Backup.RestoreAsync(directory)).ValueOrThrow();

            Assert.Equal(2, (await Db.SqlScalarAsync<int>($"SELECT parent_id FROM audit_tree WHERE id = 1")).ValueOrThrow());
            // The key is back: a row that points nowhere is refused.
            Assert.True((await Db.ExecuteSqlAsync($"INSERT INTO audit_tree VALUES (3, 99)")).IsFailure);
        }
        finally
        {
            (await Db.ExecuteSqlAsync($"DROP TABLE IF EXISTS audit_tree")).ValueOrThrow();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [SkippableFact]
    public async Task Foreign_key_cycles_are_restored()
    {
        RequireProvider();
        var directory = TempDirectory();
        try
        {
            (await Db.ExecuteSqlAsync($"CREATE TABLE audit_cycle_a (id INT PRIMARY KEY)")).ValueOrThrow();
            (await Db.ExecuteSqlAsync($"CREATE TABLE audit_cycle_b (id INT PRIMARY KEY)")).ValueOrThrow();
            (await Db.Backup.BackupAsync(directory, ["audit_cycle_a", "audit_cycle_b"])).ValueOrThrow();
            (await Db.ExecuteSqlAsync($"INSERT INTO audit_cycle_a VALUES (11)")).ValueOrThrow();
            var path = Path.Combine(directory, DataBackup.ManifestFile);
            var manifest = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!;
            var entries = manifest["tables"]!.AsArray();
            for (var i = 0; i < 2; i++)
                entries[i]!["definition"]!["foreignKeys"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject
                {
                    ["name"] = "fk_cycle_" + i, ["columns"] = new System.Text.Json.Nodes.JsonArray("id"),
                    ["referencedTable"] = entries[1 - i]!["table"]!.GetValue<string>(),
                    ["referencedColumns"] = new System.Text.Json.Nodes.JsonArray("id"),
                });
            File.WriteAllText(path, manifest.ToJsonString());
            // Foreign keys are added once the rows are in, so tables that reference each other restore on every provider.
            (await Db.Backup.RestoreAsync(directory)).ValueOrThrow();
            Assert.Equal(0, (await Db.SqlScalarAsync<int>($"SELECT COUNT(*) FROM audit_cycle_a")).ValueOrThrow());
        }
        finally
        {
            // The restored tables reference each other: the keys go first.
            var dropKey = Db.Provider.Name == "mysql" ? "DROP FOREIGN KEY" : "DROP CONSTRAINT";
            if (Db.Provider.Name != "sqlite")
                for (var i = 0; i < 2; i++)
                    await Db.ExecuteSqlAsync(SqlText.Raw($"ALTER TABLE audit_cycle_{(i == 0 ? "a" : "b")} {dropKey} fk_cycle_{i}"));
            (await Db.ExecuteSqlAsync($"DROP TABLE IF EXISTS audit_cycle_a")).ValueOrThrow();
            (await Db.ExecuteSqlAsync($"DROP TABLE IF EXISTS audit_cycle_b")).ValueOrThrow();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [CL.Data.Table(Name = "audit_case", CaseSensitiveColumnNames = true)]
    public sealed class QuotedRow
    {
        [CL.Data.Column(Name = "value")] public int Lower { get; set; }
        [CL.Data.Column(Name = "Value")] public int Upper { get; set; }
    }

    [SkippableFact]
    public async Task Quoted_postgresql_columns_keep_their_distinct_values()
    {
        RequireProvider();
        Skip.If(Db.Provider.Name != "postgresql");
        var directory = TempDirectory();
        try
        {
            (await Db.ExecuteSqlAsync(SqlText.Raw("""CREATE TABLE audit_case ("value" integer, "Value" integer)"""))).ValueOrThrow();
            (await Db.ExecuteSqlAsync($"INSERT INTO audit_case VALUES (1, 2)")).ValueOrThrow();
            (await Db.Backup.BackupAsync(directory, ["audit_case"])).ValueOrThrow();
            (await Db.Backup.RestoreAsync(directory)).ValueOrThrow();
            var row = Assert.Single((await Db.SqlQueryAsync<QuotedRow>(SqlText.Raw("""SELECT "Value", "value" FROM audit_case"""))).ValueOrThrow());
            Assert.Equal((1, 2), (row.Lower, row.Upper));
        }
        finally
        {
            (await Db.ExecuteSqlAsync($"DROP TABLE IF EXISTS audit_case")).ValueOrThrow();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    private async Task FreshTablesAsync()
    {
        (await Db.ExecuteSqlAsync($"DROP TABLE IF EXISTS {Sql.Identifier("sch_child")}")).ValueOrThrow();
        (await Db.ExecuteSqlAsync($"DROP TABLE IF EXISTS {Sql.Identifier("sch_parent")}")).ValueOrThrow();
        (await Db.Schema.SyncAsync(Maps, new SchemaSyncOptions { Force = true, Level = SchemaSyncLevel.Safe })).ValueOrThrow();
    }

    private async Task<List<(long Id, string Code, string? Note, decimal Amount, bool Enabled, Guid Ref, DateTimeOffset Seen, int? Count)>> ParentsAsync() =>
        (await Db.Query<SchemaParent>().OrderBy(p => p.Id).ToListAsync()).ValueOrThrow()
            .Select(p => (p.Id, p.Code, p.Note, p.Amount, p.Enabled, p.Ref, p.Seen, p.Count)).ToList();

    [SkippableFact]
    public async Task Backup_and_restore_round_trip_rows_and_identity()
    {
        RequireProvider();
        await FreshTablesAsync();
        var parents = Db.Repository<SchemaParent>();
        var seen = new DateTimeOffset(2026, 10, 31, 12, 30, 15, 123, TimeSpan.Zero);
        for (var i = 0; i < 5; i++)
        {
            var parent = (await parents.InsertAsync(new SchemaParent
            {
                Code = $"C{i}", Region = "eu", Note = i % 2 == 0 ? null : $"note {i}", Amount = 10.25m * i, Enabled = i % 2 == 0,
                Ref = Guid.NewGuid(), Seen = seen.AddMinutes(i), Count = i == 3 ? null : i,
            })).ValueOrThrow();
            (await Db.Repository<SchemaChild>().InsertAsync(new SchemaChild { ParentId = parent.Id, Line = 1, Text = $"child {i}" })).ValueOrThrow();
        }
        var before = await ParentsAsync();

        var directory = TempDirectory();
        try
        {
            var manifest = (await Db.Backup.BackupAsync(directory, ["sch_child", "sch_parent"])).ValueOrThrow();
            Assert.Equal(["sch_parent", "sch_child"], manifest.Tables.Select(t => t.Table));   // referenced table first
            Assert.All(manifest.Tables, t => Assert.Equal(5L, t.Rows));

            (await Db.ExecuteSqlAsync($"DELETE FROM {Sql.Identifier("sch_child")}")).ValueOrThrow();
            (await Db.ExecuteSqlAsync($"UPDATE {Sql.Identifier("sch_parent")} SET {Sql.Identifier("Amount")} = {999m}")).ValueOrThrow();

            (await Db.Backup.RestoreAsync(directory)).ValueOrThrow();
            Assert.Equal(before, await ParentsAsync());
            Assert.Equal(5L, (await Db.Query<SchemaChild>().CountAsync()).ValueOrThrow());

            var next = (await parents.InsertAsync(new SchemaParent { Code = "N", Region = "eu", Ref = Guid.NewGuid(), Seen = seen })).ValueOrThrow();
            Assert.True(next.Id > before.Max(p => p.Id), $"identity continued at {next.Id}");

            var again = await Db.Backup.BackupAsync(directory, ["sch_parent"]);
            Assert.True(again.IsFailure);   // the directory is not empty
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    private async Task<string> BackedUpParentsAsync(BackupOptions? options = null, int rows = 3)
    {
        await FreshTablesAsync();
        (await Db.ExecuteSqlAsync($"DROP TABLE IF EXISTS {Sql.Identifier("sch_child")}")).ValueOrThrow();   // a table that references the restored one must be part of the backup
        for (var i = 0; i < rows; i++)
            (await Db.Repository<SchemaParent>().InsertAsync(new SchemaParent { Code = $"K{i}", Region = "eu", Note = $"secret-note-{i}", Ref = Guid.NewGuid(), Seen = DateTimeOffset.UtcNow })).ValueOrThrow();
        var directory = TempDirectory();
        (await Db.Backup.BackupAsync(directory, options ?? BackupOptions.None, ["sch_parent"])).ValueOrThrow();
        return directory;
    }

    private async Task RefusedUntouchedAsync(string directory, BackupOptions options, long rows = 3, string code = DataErrors.ValidationCode)
    {
        var restored = await Db.Backup.RestoreAsync(directory, options);
        Assert.True(restored.IsFailure, "the restore went through");
        Assert.Equal(code, restored.Error!.Code);
        Assert.Equal(rows, (await Db.Query<SchemaParent>().CountAsync()).ValueOrThrow());   // nothing was dropped
    }

    [SkippableFact]
    public async Task Restore_compares_each_rows_file_with_the_hash_in_the_manifest()
    {
        RequireProvider();
        var directory = await BackedUpParentsAsync();
        try
        {
            var manifest = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(directory, DataBackup.ManifestFile)))!;
            var entry = manifest["tables"]![0]!;
            Assert.Matches("^[0-9a-f]{64}$", entry["sha256"]!.GetValue<string>());

            // Same shape, same number of rows, one value changed: only the hash notices.
            var file = Path.Combine(directory, entry["file"]!.GetValue<string>());
            var original = File.ReadAllText(file);
            File.WriteAllText(file, original.Replace("secret-note-1", "secret-note-X"));
            await RefusedUntouchedAsync(directory, BackupOptions.None);

            File.WriteAllText(file, original);
            (await Db.Backup.RestoreAsync(directory)).ValueOrThrow();
            Assert.Equal(3L, (await Db.Query<SchemaParent>().CountAsync()).ValueOrThrow());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [SkippableFact]
    public async Task A_signed_backup_is_refused_when_unsigned_changed_or_signed_with_another_key()
    {
        RequireProvider();
        var key = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
        var signed = new BackupOptions { SigningKey = key };
        var directory = await BackedUpParentsAsync(signed);
        try
        {
            var signaturePath = Path.Combine(directory, "manifest.sig");
            Assert.True(File.Exists(signaturePath));
            await RefusedUntouchedAsync(directory, new BackupOptions { SigningKey = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32) });

            // Someone who can write the directory changes a row and fixes the hash in the manifest: the signature still catches it.
            var manifestPath = Path.Combine(directory, DataBackup.ManifestFile);
            var manifestText = File.ReadAllText(manifestPath);
            var manifest = System.Text.Json.Nodes.JsonNode.Parse(manifestText)!;
            var file = Path.Combine(directory, manifest["tables"]![0]!["file"]!.GetValue<string>());
            var rows = File.ReadAllText(file);
            File.WriteAllText(file, rows.Replace("secret-note-1", "secret-note-X"));
            manifest["tables"]![0]!["sha256"] = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file)));
            File.WriteAllText(manifestPath, manifest.ToJsonString());
            await RefusedUntouchedAsync(directory, signed);
            (await Db.Backup.RestoreAsync(directory)).ValueOrThrow();   // without the key nobody checks the signature (documented)

            File.WriteAllText(file, rows);
            File.WriteAllText(manifestPath, manifestText);
            var signature = File.ReadAllText(signaturePath);
            File.Delete(signaturePath);
            await RefusedUntouchedAsync(directory, signed);

            File.WriteAllText(signaturePath, signature);
            (await Db.Backup.RestoreAsync(directory, signed)).ValueOrThrow();
            Assert.Equal(["secret-note-0", "secret-note-1", "secret-note-2"],
                (await Db.Query<SchemaParent>().OrderBy(p => p.Id).ToListAsync()).ValueOrThrow().Select(p => p.Note));

            Assert.Equal(DataErrors.ValidationCode, (await Db.Backup.RestoreAsync(directory, new BackupOptions { SigningKey = new byte[4] })).Error!.Code);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [SkippableFact]
    public async Task An_encrypted_backup_holds_no_readable_rows_and_restores_only_with_its_key()
    {
        RequireProvider();
        var key = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
        var options = new BackupOptions { EncryptionKey = key, SigningKey = key };
        var directory = await BackedUpParentsAsync(options, rows: 700);   // more than one 64 KB chunk
        try
        {
            var file = Directory.GetFiles(directory, "*.jsonl").Single();
            var bytes = File.ReadAllBytes(file);
            Assert.True(bytes.Length > 70_000, $"{bytes.Length} bytes");
            Assert.DoesNotContain("secret-note", System.Text.Encoding.Latin1.GetString(bytes));

            await RefusedUntouchedAsync(directory, new BackupOptions { SigningKey = key }, rows: 700);   // no key
            await RefusedUntouchedAsync(directory, options with { EncryptionKey = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32) }, rows: 700);
            Assert.Equal(DataErrors.ValidationCode, (await Db.Backup.RestoreAsync(directory, new BackupOptions { EncryptionKey = new byte[16] })).Error!.Code);

            // Cut off inside the file (hash check off, as for a backup someone re-hashed): the last chunk is missing.
            var manifestPath = Path.Combine(directory, DataBackup.ManifestFile);
            var manifestText = File.ReadAllText(manifestPath);
            var manifest = System.Text.Json.Nodes.JsonNode.Parse(manifestText)!;
            manifest["tables"]![0]!.AsObject().Remove("sha256");
            File.WriteAllText(manifestPath, manifest.ToJsonString());
            File.WriteAllBytes(file, bytes[..(bytes.Length - 40)]);
            await RefusedUntouchedAsync(directory, new BackupOptions { EncryptionKey = key }, rows: 700);
            File.WriteAllBytes(file, bytes);
            File.WriteAllText(manifestPath, manifestText);

            (await Db.ExecuteSqlAsync($"DELETE FROM {Sql.Identifier("sch_parent")}")).ValueOrThrow();
            (await Db.Backup.RestoreAsync(directory, options)).ValueOrThrow();
            var notes = (await Db.Query<SchemaParent>().OrderBy(p => p.Id).ToListAsync()).ValueOrThrow().Select(p => p.Note).ToList();
            Assert.Equal(Enumerable.Range(0, 700).Select(i => $"secret-note-{i}"), notes);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [SkippableFact]
    public async Task A_restore_that_fails_while_loading_rows_leaves_the_tables_as_they_were()
    {
        RequireProvider();
        var directory = await BackedUpParentsAsync();
        try
        {
            // An old-style backup (no hash) whose rows cannot be loaded: the last row repeats the first one's key.
            var manifestPath = Path.Combine(directory, DataBackup.ManifestFile);
            var manifest = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(manifestPath))!;
            manifest["tables"]![0]!.AsObject().Remove("sha256");
            File.WriteAllText(manifestPath, manifest.ToJsonString());
            var file = Directory.GetFiles(directory, "*.jsonl").Single();
            var lines = File.ReadAllLines(file);
            lines[^1] = lines[1];
            File.WriteAllLines(file, lines);

            var restored = await Db.Backup.RestoreAsync(directory);
            Assert.True(restored.IsFailure);
            Assert.Equal(DataErrors.DuplicateKeyCode, restored.Error!.Code);
            Assert.Equal(["K0", "K1", "K2"], (await Db.Query<SchemaParent>().OrderBy(p => p.Id).ToListAsync()).ValueOrThrow().Select(p => p.Code));
            (await Db.Repository<SchemaParent>().InsertAsync(new SchemaParent { Code = "after", Region = "eu", Ref = Guid.NewGuid(), Seen = DateTimeOffset.UtcNow })).ValueOrThrow();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [SkippableFact]
    public async Task Restore_refuses_a_tampered_manifest_before_touching_any_table()
    {
        RequireProvider();
        await FreshTablesAsync();
        (await Db.Repository<SchemaParent>().InsertAsync(new SchemaParent { Code = "T", Region = "eu", Ref = Guid.NewGuid(), Seen = DateTimeOffset.UtcNow })).ValueOrThrow();
        var directory = TempDirectory();
        try
        {
            (await Db.Backup.BackupAsync(directory, ["sch_parent"])).ValueOrThrow();
            var path = Path.Combine(directory, DataBackup.ManifestFile);
            var original = File.ReadAllText(path);

            async Task RefusedAsync(Action<System.Text.Json.Nodes.JsonNode> tamper)
            {
                var manifest = System.Text.Json.Nodes.JsonNode.Parse(original)!;
                tamper(manifest["tables"]![0]!);
                File.WriteAllText(path, manifest.ToJsonString());
                var restored = await Db.Backup.RestoreAsync(directory);
                Assert.Equal(DataErrors.ValidationCode, restored.Error!.Code);
                Assert.Equal(1L, (await Db.Query<SchemaParent>().CountAsync()).ValueOrThrow());   // nothing was dropped
            }

            var injected = "0); DROP TABLE " + Db.Provider.Dialect.QuoteIdentifier("sch_child") + "; --";
            await RefusedAsync(t => t["definition"]!["columns"]![1]!["storeType"] = "integer " + injected);
            await RefusedAsync(t => t["definition"]!["columns"]![1]!["defaultSql"] = injected);
            await RefusedAsync(t => t["definition"]!["columns"]![1]!["defaultSql"] = "(SELECT 1)");
            await RefusedAsync(t => t["definition"]!["columns"]![1]!["collation"] = "x " + injected);
            await RefusedAsync(t => t["definition"]!["options"] = new System.Text.Json.Nodes.JsonObject { ["engine"] = "InnoDB " + injected });
            await RefusedAsync(t => t["file"] = Path.Combine("..", "elsewhere.jsonl"));
            Assert.NotNull((await Db.Provider.Introspector!.ReadTableAsync(Db, "sch_child")).ValueOrThrow());
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [SkippableFact]
    public async Task Snapshots_are_sqlite_only()
    {
        RequireProvider();
        var file = Path.Combine(Path.GetTempPath(), $"cl-data-snap-{Guid.NewGuid():N}.db");
        try
        {
            var snapshot = await Db.Backup.SnapshotAsync(file);
            if (Db.Provider.Name == "sqlite")
            {
                snapshot.ThrowIfFailure();
                Assert.True(new FileInfo(file).Length > 0);
            }
            else
            {
                Assert.True(snapshot.IsFailure);
                Assert.Equal(DataErrors.UnsupportedCode, snapshot.Error!.Code);
            }
        }
        finally
        {
            if (File.Exists(file)) File.Delete(file);
        }
    }

    [SkippableFact]
    public async Task Destructive_sync_backs_the_table_up_first()
    {
        RequireProvider();
        await FreshTablesAsync();
        (await Db.Repository<SchemaParent>().InsertAsync(new SchemaParent { Code = "B", Region = "eu", Ref = Guid.NewGuid(), Seen = DateTimeOffset.UtcNow })).ValueOrThrow();
        var parent = (await Db.Provider.Introspector!.ReadTableAsync(Db, "sch_parent")).ValueOrThrow()!;
        foreach (var statement in Db.Provider.Ddl.Generate(new AddColumnChange("sch_parent", parent.Schema, new ColumnSchema("Extra", parent.Column("Count")!.StoreType, true))))
            (await Db.ExecuteSqlAsync(SqlText.Raw(statement))).ValueOrThrow();

        var root = TempDirectory();
        Db.Config.BackupDirectory = root;
        try
        {
            (await Db.Schema.SyncAsync(Maps, new SchemaSyncOptions { Force = true, Level = SchemaSyncLevel.Full })).ValueOrThrow();
            var folder = Assert.Single(Directory.GetDirectories(root));
            Assert.True(File.Exists(Path.Combine(folder, DataBackup.ManifestFile)));
            var rows = Assert.Single(Directory.GetFiles(folder, "*.jsonl"));
            Assert.Equal(2, File.ReadAllLines(rows).Length);   // header + one row
            Assert.Null((await Db.Provider.Introspector!.ReadTableAsync(Db, "sch_parent")).ValueOrThrow()!.Column("Extra"));
        }
        finally
        {
            Db.Config.BackupDirectory = null;
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
