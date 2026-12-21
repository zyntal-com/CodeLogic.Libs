using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CL.Data.Errors;
using CL.Data.Execution;
using CL.Data.Schema;
using CL.Data.Sql;
using CodeLogic.Core.Results;

namespace CL.Data.Backup;

/// <summary>One table in a backup.</summary>
/// <param name="Table">Table name.</param>
/// <param name="Schema">Schema, where the provider has schemas.</param>
/// <param name="File">Rows file, relative to the backup directory.</param>
/// <param name="Rows">Number of rows written.</param>
/// <param name="Definition">The table as it was read from the catalog.</param>
public sealed record BackupTable(string Table, string? Schema, string File, long Rows, TableSchema Definition)
{
    /// <summary>
    /// The highest identity value the table had handed out, where the provider records it (SQLite <c>AUTOINCREMENT</c>):
    /// restore continues after it, so the value of a deleted row is not used again. Null in older backups and elsewhere.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? IdentityHighWater { get; init; }

    /// <summary>
    /// SHA-256 of the rows file as it was written (lower-case hex). A restore compares it before it changes anything.
    /// Null in older backups, whose files are then only checked for their shape and row count.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Sha256 { get; init; }
}

/// <summary>Describes a backup directory (<c>manifest.json</c>).</summary>
/// <param name="FormatVersion">Format version (1).</param>
/// <param name="Provider">Provider that wrote it; restores go to the same provider.</param>
/// <param name="CreatedAt">When it was written.</param>
/// <param name="Tables">Tables, in the order they can be restored (referenced tables first).</param>
public sealed record BackupManifest(int FormatVersion, string Provider, DateTimeOffset CreatedAt, IReadOnlyList<BackupTable> Tables)
{
    /// <summary>How the rows files are encrypted (<c>aes-256-gcm</c>); null for plain files.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Encryption { get; init; }
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(BackupManifest))]
internal sealed partial class BackupJsonContext : JsonSerializerContext;

/// <summary>
/// Logical backups of tables (<c>db.Backup</c>): the table definitions go to <c>manifest.json</c> and the rows to one
/// JSON-lines file per table, streamed so large tables never sit in memory. Restore recreates the tables on the same
/// provider and reinserts the rows, keeping identity values. A backup holds columns, keys, indexes and foreign keys; other
/// check constraints than a JSON column's, computed columns and triggers are not part of it. SQLite also has <see cref="SnapshotAsync"/>, a
/// native copy of the whole file.
/// </summary>
public sealed class DataBackup
{
    /// <summary>Name of the manifest file in a backup directory.</summary>
    public const string ManifestFile = "manifest.json";

    private const int FormatVersion = 1;
    private readonly Database _db;

    internal DataBackup(Database db) => _db = db;

    /// <summary>
    /// Writes <paramref name="tables"/> (default: every table in <paramref name="schema"/>) to
    /// <paramref name="directory"/>, which must be empty or missing. All tables are read in one snapshot, so related rows
    /// agree, without blocking writers. On SQL Server that needs <c>ALLOW_SNAPSHOT_ISOLATION ON</c>; without it the tables
    /// are read one after the other.
    /// </summary>
    public ValueTask<Result<BackupManifest>> BackupAsync(string directory, IReadOnlyList<string>? tables = null, string? schema = null, CancellationToken ct = default) =>
        BackupAsync(directory, BackupOptions.None, tables, schema, ct);

    /// <summary>
    /// <see cref="BackupAsync(string, IReadOnlyList{string}?, string?, CancellationToken)"/> with keys: the manifest is
    /// signed with <see cref="BackupOptions.SigningKey"/> and the rows files are encrypted with
    /// <see cref="BackupOptions.EncryptionKey"/>. Either way the manifest records the SHA-256 of every rows file.
    /// </summary>
    public async ValueTask<Result<BackupManifest>> BackupAsync(string directory, BackupOptions options, IReadOnlyList<string>? tables = null, string? schema = null, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentNullException.ThrowIfNull(options);
        if (BackupCrypto.Check(options) is { } badKey) return DataErrors.Validation(badKey);
        if (_db.Provider.Introspector is not { } introspector) return DataErrors.Unsupported($"{_db.Provider.Name} has no schema introspector.");
        if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any())
            return DataErrors.Validation($"Backup directory '{directory}' is not empty.");

        // Every table as of one moment: rows committed while the backup runs would otherwise be in some tables and not in others.
        if (_db.Transaction is null)
        {
            var begun = await DataTransaction.BeginSnapshotAsync(_db, ct).ConfigureAwait(false);
            if (begun.IsFailure) return begun.Error!;
            if (begun.Value is { } snapshot)
            {
                await using var lifetime = snapshot.ConfigureAwait(false);   // rolls back: it only read
                return await snapshot.Db.Backup.BackupAsync(directory, options, tables, schema, ct).ConfigureAwait(false);
            }
        }

        if (tables is null)
        {
            var listed = await introspector.ListTablesAsync(_db, schema, ct).ConfigureAwait(false);
            if (listed.IsFailure) return listed.Error!;
            tables = listed.Value!;
        }

        List<TableSchema> definitions = [];
        foreach (var table in tables)
        {
            var read = await introspector.ReadTableAsync(_db, table, schema, ct).ConfigureAwait(false);
            if (read.IsFailure) return read.Error!;
            if (read.Value is null) return DataErrors.NotFound($"Table '{table}' does not exist.");
            var check = await introspector.CheckLogicalBackupAsync(_db, read.Value.Name, read.Value.Schema, ct).ConfigureAwait(false);
            if (check.IsFailure) return check.Error!;
            definitions.Add(read.Value);
        }

        var ordered = DependencyOrder(definitions);
        if (ordered.IsFailure) return ordered.Error!;
        var entries = ordered.Value!.Select((definition, index) =>
            new BackupTable(definition.Name, definition.Schema, $"{index + 1:D3}-{SafeFileName(definition.Name)}.jsonl", 0, definition)).ToArray();
        var manifest = new BackupManifest(FormatVersion, _db.Provider.Name, _db.Options.Time.GetUtcNow(), entries)
        {
            Encryption = options.EncryptionKey is null ? null : BackupCrypto.Algorithm,
        };
        if (BackupValidator.Check(manifest, directory) is { } problem) return problem;

        CreatePrivateDirectory(directory);
        for (var index = 0; index < entries.Length; index++)
        {
            var entry = entries[index];
            var definition = entry.Definition;
            var file = new RowsFile(Path.Combine(directory, entry.File), options.EncryptionKey);
            var written = await WriteRowsAsync(definition, file, ct).ConfigureAwait(false);
            if (written.IsFailure) return written.Error!;
            // Read after the rows, so the mark is never below a backed-up value.
            long? highWater = null;
            if (_db.Provider.Ddl.IdentityHighWaterSql(definition) is { } highWaterSql)
            {
                var mark = await _db.SqlScalarAsync<long?>(SqlText.Raw(highWaterSql), SqlIntent.ReadPrimary, ct).ConfigureAwait(false);
                if (mark.IsFailure) return mark.Error!;
                highWater = mark.Value;
            }
            entries[index] = entry with { Rows = written.Value, IdentityHighWater = highWater, Sha256 = file.Sha256 };
        }

        var json = JsonSerializer.SerializeToUtf8Bytes(manifest, BackupJsonContext.Default.BackupManifest);
        var stream = CreatePrivate(Path.Combine(directory, ManifestFile));
        await using (stream.ConfigureAwait(false))
        {
            await stream.WriteAsync(json, ct).ConfigureAwait(false);
        }
        if (options.SigningKey is { } signingKey)
        {
            var signature = CreatePrivate(Path.Combine(directory, BackupCrypto.SignatureFile));
            await using (signature.ConfigureAwait(false))
            {
                await signature.WriteAsync(Encoding.ASCII.GetBytes(BackupCrypto.Sign(signingKey, json)), ct).ConfigureAwait(false);
            }
        }
        return manifest;
    }

    /// <summary>
    /// Restores the backup in <paramref name="directory"/>: drops the backed-up tables (children first), recreates
    /// them and reinserts their rows. Everything that can be checked is checked before a table is dropped: the manifest
    /// (store types, collations, defaults and table options must be plain values; a default may only be a literal or a
    /// known function such as <c>CURRENT_TIMESTAMP</c>; every rows file must lie inside <paramref name="directory"/>), the
    /// DDL, and each rows file and its columns. A failure there returns <c>data.validation</c> or <c>data.not_found</c>
    /// and touches nothing.
    /// <para>Where DDL is transactional (all but MySQL) the whole restore is one transaction: any later failure rolls
    /// back to the tables as they were. On MySQL the tables are created and filled under staging names and swapped in with
    /// one atomic <c>RENAME TABLE</c>; a failure before the swap leaves the live tables untouched.</para>
    /// <para>A table that other tables reference through a foreign key can be restored without those tables on SQLite
    /// (their rows are kept, and the restore is rolled back if any would be left without its referenced row). The other
    /// databases refuse to drop such a table: the restore fails and nothing is changed; back up and restore the
    /// referencing tables with it. The next table sync inspects the restored tables again.</para>
    /// Restore only backups you trust: the rows are inserted as they are.
    /// </summary>
    public ValueTask<Result<BackupManifest>> RestoreAsync(string directory, CancellationToken ct = default) => RestoreAsync(directory, BackupOptions.None, ct);

    /// <summary>
    /// <see cref="RestoreAsync(string, CancellationToken)"/> with keys. With <see cref="BackupOptions.SigningKey"/> the
    /// backup must carry a signature made with that key, and every rows file must match the SHA-256 the signed manifest
    /// records: a backup that is unsigned or was changed returns <c>data.validation</c> and nothing is touched. An
    /// encrypted backup needs its <see cref="BackupOptions.EncryptionKey"/>. Without a signing key a signature is not
    /// looked at; the recorded hashes are still compared, which catches damage but not someone who rewrites the manifest
    /// as well.
    /// </summary>
    public async ValueTask<Result<BackupManifest>> RestoreAsync(string directory, BackupOptions options, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentNullException.ThrowIfNull(options);
        if (BackupCrypto.Check(options) is { } badKey) return DataErrors.Validation(badKey);
        var manifestPath = Path.Combine(directory, ManifestFile);
        if (!File.Exists(manifestPath)) return DataErrors.NotFound($"No backup manifest in '{directory}'.");
        if (_db.Transaction is not null) return DataErrors.Validation("A restore runs in its own transaction; start it outside a transaction.");
        BackupManifest? manifest;
        var manifestBytes = await File.ReadAllBytesAsync(manifestPath, ct).ConfigureAwait(false);
        if (options.SigningKey is { } signingKey)
        {
            // Before the manifest is even parsed: nothing in an unsigned or changed backup is acted on.
            var signaturePath = Path.Combine(directory, BackupCrypto.SignatureFile);
            if (!File.Exists(signaturePath)) return DataErrors.Validation($"The backup in '{directory}' is not signed ('{BackupCrypto.SignatureFile}' is missing).");
            var signature = await File.ReadAllTextAsync(signaturePath, ct).ConfigureAwait(false);
            if (!BackupCrypto.SignatureMatches(signingKey, manifestBytes, signature))
                return DataErrors.Validation($"The signature of the backup in '{directory}' does not match: it was signed with another key or changed afterwards.");
        }
        try
        {
            manifest = JsonSerializer.Deserialize(manifestBytes, BackupJsonContext.Default.BackupManifest);
        }
        catch (JsonException ex)
        {
            // A manifest that was cut short or edited by hand: an expected failure, not an exception.
            return DataErrors.Validation($"'{manifestPath}' is not valid JSON (line {ex.LineNumber + 1}, position {ex.BytePositionInLine + 1}).", ex.Message);
        }
        if (manifest is null || manifest.FormatVersion != FormatVersion || manifest.Provider is null || manifest.Tables is null)
            return DataErrors.Validation($"'{manifestPath}' is not a CL.Data backup (format {FormatVersion}).");
        if (!string.Equals(manifest.Provider, _db.Provider.Name, StringComparison.OrdinalIgnoreCase))
            return DataErrors.Unsupported($"The backup was written by {manifest.Provider}; restore it to the same provider.");
        if (manifest.Tables is null) return DataErrors.Validation($"'{manifestPath}' lists no tables.");
        // Types, collations, defaults and options become DDL text: refuse anything but plain values before dropping a table.
        if (BackupValidator.Check(manifest, directory) is { } unsafeManifest) return unsafeManifest;
        if (manifest.Encryption is not null && !string.Equals(manifest.Encryption, BackupCrypto.Algorithm, StringComparison.Ordinal))
            return DataErrors.Unsupported($"The backup is encrypted with '{manifest.Encryption}', which this version cannot read.");
        if (manifest.Encryption is not null && options.EncryptionKey is null)
            return DataErrors.Validation("The backup is encrypted; pass its key in BackupOptions.EncryptionKey.");
        // The signature covers the manifest; the hashes in it are what tie the rows files to it.
        if (options.SigningKey is not null && manifest.Tables.FirstOrDefault(t => t is { Sha256: null }) is { } unhashed)
            return DataErrors.Validation($"The signed manifest records no SHA-256 for table '{unhashed.Table}'; its rows cannot be verified.");
        var rowsKey = manifest.Encryption is null ? null : options.EncryptionKey;

        // Plan every table before the first one is dropped: its DDL, its rows file and the columns to insert.
        var ddl = _db.Provider.Ddl;
        List<RestoreTable> tables = [];
        var ordered = DependencyOrder(manifest.Tables.Select(t => t.Definition).ToList());
        if (ordered.IsFailure) return ordered.Error!;
        var entries = manifest.Tables.ToDictionary(t => t.Definition);
        foreach (var definition in ordered.Value!)
        {
            var entry = entries[definition];
            var planned = await PlanAsync(entry, new RowsFile(Path.Combine(directory, entry.File), rowsKey), verifyRows: !ddl.TransactionalDdl, ct).ConfigureAwait(false);
            if (planned.IsFailure) return planned.Error!;
            tables.Add(planned.Value!);
        }

        if (!ddl.TransactionalDdl)
        {
            var stepwise = ddl.RenameTablesSql([("a", "b")], null) is null
                ? await RestoreTablesAsync(_db, tables, inTransaction: false, ct).ConfigureAwait(false)
                : await RestoreStagedAsync(tables, ct).ConfigureAwait(false);
            return stepwise.IsFailure ? stepwise.Error! : manifest;
        }

        // Session setup switches SQLite's foreign keys off: dropping a table would otherwise delete or change the rows
        // that reference it. The keys are checked before the commit instead.
        var begun = await DataTransaction.BeginAsync(_db, null, ct, ddl.SessionSetup, ddl.SessionTeardown).ConfigureAwait(false);
        if (begun.IsFailure) return begun.Error!;
        var tx = begun.Value!;
        await using var txLifetime = tx.ConfigureAwait(false);
        var restored = await RestoreTablesAsync(tx.Db, tables, inTransaction: true, ct).ConfigureAwait(false);
        if (restored.IsFailure) return restored.Error!;   // disposing the transaction rolls everything back
        if (ddl.IntegrityCheckSql is { } check)
        {
            var violations = await tx.Db.SqlReadAsync(SqlText.Raw(check), static _ => 0, SqlIntent.ReadPrimary, ct).ConfigureAwait(false);
            if (violations.IsFailure) return violations.Error!;
            if (violations.Value!.Count > 0)
                return DataErrors.ForeignKeyViolation("Rows would violate a foreign key after the restore (a table outside the backup references rows that are not in it); nothing was changed.");
        }
        var committed = await tx.CommitAsync(ct).ConfigureAwait(false);
        return committed.IsFailure ? committed.Error! : manifest;
    }

    /// <summary>Drops, recreates and fills <paramref name="tables"/> through <paramref name="db"/> (the restore transaction, where there is one).</summary>
    private async ValueTask<Result> RestoreTablesAsync(Database db, List<RestoreTable> tables, bool inTransaction, CancellationToken ct)
    {
        var provider = _db.Provider;
        var dialect = provider.Dialect;
        if (provider.Introspector is { } catalog)
            foreach (var table in tables)
            {
                var check = await catalog.CheckLogicalBackupAsync(db, table.Entry.Table, table.Entry.Schema, ct).ConfigureAwait(false);
                if (check.IsFailure) return check.Error!;
            }
        // The tables come back in their backed-up shape: the next sync must compare them with the models again. Forgetting
        // first is the safe order where the restore cannot be rolled back.
        foreach (var table in tables)
        {
            var syncedSchema = provider.Capabilities.Schemas ? table.Entry.Schema ?? provider.GetDefaultSchema(_db.Config) : null;
            var forgotten = await db.Schema.ForgetAsync(table.Entry.Table, syncedSchema, ct).ConfigureAwait(false);
            if (forgotten.IsFailure) return forgotten.Error!;
        }

        var names = Enumerable.Reverse(tables).Select(t => dialect.QuoteTable(t.Entry.Table, t.Entry.Schema)).ToArray();
        // Without a transaction to roll back, all tables go in one statement: MySQL drops all of them or (when a table
        // outside the backup references one) none.
        IEnumerable<string> drops = inTransaction || names.Length == 0 ? names.Select(n => "DROP TABLE IF EXISTS " + n) : ["DROP TABLE IF EXISTS " + string.Join(", ", names)];
        foreach (var drop in drops)
        {
            var dropped = await db.ExecuteSqlAsync(SqlText.Raw(drop), ct).ConfigureAwait(false);
            if (dropped.IsFailure) return dropped.Error!;
        }

        foreach (var table in tables)
        {
            foreach (var statement in table.Create)
            {
                var created = await db.ExecuteSqlAsync(SqlText.Raw(statement), ct).ConfigureAwait(false);
                if (created.IsFailure) return DataErrors.SchemaSyncFailed(table.Entry.Table, statement, created.Error);
            }
            if (inTransaction)
            {
                var filled = await FillAsync(db, table, ct).ConfigureAwait(false);
                if (filled.IsFailure) return filled.Error!;
                continue;
            }
            var begun = await db.BeginTransactionAsync(null, ct).ConfigureAwait(false);
            if (begun.IsFailure) return begun.Error!;
            var tx = begun.Value!;
            await using var txLifetime = tx.ConfigureAwait(false);
            var rows = await FillAsync(tx.Db, table, ct).ConfigureAwait(false);
            if (rows.IsFailure) return rows.Error!;
            var committed = await tx.CommitAsync(ct).ConfigureAwait(false);
            if (committed.IsFailure) return committed.Error!;
        }

        foreach (var table in tables)
            foreach (var statement in table.ForeignKeys)
            {
                var added = await db.ExecuteSqlAsync(SqlText.Raw(statement), ct).ConfigureAwait(false);
                if (added.IsFailure) return DataErrors.SchemaSyncFailed(table.Entry.Table, statement, added.Error);
            }
        return Result.Success();
    }

    /// <summary>
    /// Restore where DDL cannot be rolled back but tables can be renamed atomically (MySQL): every table is created and
    /// filled under a staging name while the live tables stay as they are, then one statement swaps all of them in. A
    /// failure before the swap drops the staging tables and changes nothing.
    /// </summary>
    private async ValueTask<Result> RestoreStagedAsync(List<RestoreTable> tables, CancellationToken ct)
    {
        var provider = _db.Provider;
        var dialect = provider.Dialect;
        var ddl = provider.Ddl;
        if (tables.Count == 0) return Result.Success();
        if (provider.Introspector is not { } catalog) return DataErrors.Unsupported($"{provider.Name} has no schema introspector.");
        var schema = tables[0].Entry.Schema;
        var restored = tables.Select(t => t.Entry.Table).ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var table in tables)
        {
            var check = await catalog.CheckLogicalBackupAsync(_db, table.Entry.Table, table.Entry.Schema, ct).ConfigureAwait(false);
            if (check.IsFailure) return check.Error!;
            // A table outside the backup that references a restored one would follow it through the rename and keep the
            // old table alive: refuse before anything is created.
            if (ddl.ReferencingTablesSql(table.Entry.Table, table.Entry.Schema) is not { } referencing) continue;
            var referrers = await _db.SqlReadAsync(referencing, static r => r.GetString(0), SqlIntent.ReadPrimary, ct).ConfigureAwait(false);
            if (referrers.IsFailure) return referrers.Error!;
            if (referrers.Value!.FirstOrDefault(r => !restored.Contains(r)) is { } outside)
                return DataErrors.ForeignKeyViolation(
                    $"Table '{outside}' references '{table.Entry.Table}' and is not part of the backup; nothing was changed. Back up and restore the referencing tables with it.");
        }

        var listed = await catalog.ListTablesAsync(_db, schema, ct).ConfigureAwait(false);
        if (listed.IsFailure) return listed.Error!;
        var existing = listed.Value!.ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Fixed names, so what an interrupted restore left behind is cleared by the next one.
        var staging = tables.Select((_, i) => $"cl_restore_{i + 1}").ToArray();
        var retired = tables.Select((_, i) => $"cl_retired_{i + 1}").ToArray();
        string DropAll(IEnumerable<string> names) => "DROP TABLE IF EXISTS " + string.Join(", ", names.Select(n => dialect.QuoteTable(n, schema)));
        async ValueTask<Result> FailAsync(Error error)
        {
            await _db.ExecuteSqlAsync(SqlText.Raw(DropAll(staging)), CancellationToken.None).ConfigureAwait(false);   // best effort; the live tables are untouched
            return error;
        }

        var cleared = await _db.ExecuteSqlAsync(SqlText.Raw(DropAll(staging.Concat(retired))), ct).ConfigureAwait(false);
        if (cleared.IsFailure) return cleared.Error!;

        for (var i = 0; i < tables.Count; i++)
        {
            // Foreign keys are added once the tables carry their own names (constraint names are unique in a database).
            var staged = tables[i].Definition with { Name = staging[i], ForeignKeys = [] };
            IReadOnlyList<string> create;
            try { create = ddl.Generate(new CreateTableChange(staged)); }
            catch (SqlRenderException ex) { return await FailAsync(DataErrors.Validation($"Table '{tables[i].Entry.Table}' of the backup cannot be created: {ex.Message}")).ConfigureAwait(false); }
            foreach (var statement in create)
            {
                var created = await _db.ExecuteSqlAsync(SqlText.Raw(statement), ct).ConfigureAwait(false);
                if (created.IsFailure) return await FailAsync(DataErrors.SchemaSyncFailed(tables[i].Entry.Table, statement, created.Error)).ConfigureAwait(false);
            }
            var begun = await _db.BeginTransactionAsync(null, ct).ConfigureAwait(false);
            if (begun.IsFailure) return await FailAsync(begun.Error!).ConfigureAwait(false);
            var tx = begun.Value!;
            await using (tx.ConfigureAwait(false))
            {
                var rows = await FillAsync(tx.Db, tables[i] with { Definition = staged }, ct).ConfigureAwait(false);
                if (rows.IsFailure) return await FailAsync(rows.Error!).ConfigureAwait(false);
                var committed = await tx.CommitAsync(ct).ConfigureAwait(false);
                if (committed.IsFailure) return await FailAsync(committed.Error!).ConfigureAwait(false);
            }
        }

        // The tables come back in their backed-up shape: the next sync must compare them with the models again.
        foreach (var table in tables)
        {
            var syncedSchema = provider.Capabilities.Schemas ? table.Entry.Schema ?? provider.GetDefaultSchema(_db.Config) : null;
            var forgotten = await _db.Schema.ForgetAsync(table.Entry.Table, syncedSchema, ct).ConfigureAwait(false);
            if (forgotten.IsFailure) return await FailAsync(forgotten.Error!).ConfigureAwait(false);
        }

        List<(string From, string To)> swap = [];
        List<string> old = [];
        for (var i = 0; i < tables.Count; i++)
        {
            if (existing.Contains(tables[i].Entry.Table))
            {
                swap.Add((tables[i].Entry.Table, retired[i]));
                old.Add(retired[i]);
            }
            swap.Add((staging[i], tables[i].Entry.Table));
        }
        var swapped = await _db.ExecuteSqlAsync(SqlText.Raw(ddl.RenameTablesSql(swap, schema)!), ct).ConfigureAwait(false);
        if (swapped.IsFailure) return await FailAsync(swapped.Error!).ConfigureAwait(false);

        if (old.Count > 0)
        {
            var dropped = await _db.ExecuteSqlAsync(SqlText.Raw(DropAll(Enumerable.Reverse(old))), CancellationToken.None).ConfigureAwait(false);
            if (dropped.IsFailure)
            {
                // Something still holds on to an old table: put everything back as it was.
                var back = swap.AsEnumerable().Reverse().Select(r => (r.To, r.From)).ToList();
                var undone = await _db.ExecuteSqlAsync(SqlText.Raw(ddl.RenameTablesSql(back, schema)!), CancellationToken.None).ConfigureAwait(false);
                return undone.IsFailure ? dropped.Error! : await FailAsync(dropped.Error!).ConfigureAwait(false);
            }
        }

        foreach (var table in tables)
            foreach (var statement in table.ForeignKeys)
            {
                var added = await _db.ExecuteSqlAsync(SqlText.Raw(statement), ct).ConfigureAwait(false);
                if (added.IsFailure) return DataErrors.SchemaSyncFailed(table.Entry.Table, statement, added.Error);
            }
        return Result.Success();
    }

    /// <summary>A consistent copy of the whole database file (SQLite <c>VACUUM INTO</c>); <c>data.unsupported</c> elsewhere.</summary>
    public async ValueTask<Result> SnapshotAsync(string file, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(file);
        if (_db.Provider.SnapshotSql(file) is not { } sql) return DataErrors.Unsupported($"{_db.Provider.Name} has no file snapshots; use BackupAsync.");
        if (File.Exists(file)) return DataErrors.Validation($"'{file}' already exists.");
        var done = await _db.ExecuteSqlAsync(SqlText.Raw(sql), ct).ConfigureAwait(false);
        if (done.IsFailure) return done.Error!;
        // The engine creates the copy with the process umask; like a logical backup it is for its owner only.
        if (!OperatingSystem.IsWindows() && File.Exists(file)) File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        return Result.Success();
    }

    // ── Writing rows ────────────────────────────────────────────────────────

    /// <summary>A rows file: where it is, the key it is encrypted with, and (once written) its hash.</summary>
    private sealed class RowsFile(string path, byte[]? key)
    {
        public string Path => path;
        public string? Sha256 { get; set; }

        /// <summary>Opens the file for reading its rows as text.</summary>
        public StreamReader Open() => Open(out _);

        /// <summary>Opens the file for reading its rows as text; <paramref name="hash"/> has its SHA-256 once it was read to the end.</summary>
        public StreamReader Open(out HashingReadStream hash)
        {
            Stream stream = hash = new HashingReadStream(File.OpenRead(path));
            if (key is not null) stream = new DecryptingReadStream(stream, key);
            return new StreamReader(stream, Encoding.UTF8);
        }

        /// <summary>Creates the file; what is written is hashed as stored and encrypted when there is a key.</summary>
        public (Stream Rows, HashingWriteStream Hash, EncryptingWriteStream? Cipher) Create()
        {
            var hash = new HashingWriteStream(CreatePrivate(path));
            var cipher = key is null ? null : new EncryptingWriteStream(hash, key);
            return (cipher ?? (Stream)hash, hash, cipher);
        }
    }

    private ValueTask<Result<long>> WriteRowsAsync(TableSchema table, RowsFile path, CancellationToken ct)
    {
        var dialect = _db.Provider.Dialect;
        var columns = string.Join(", ", table.Columns.Select(_db.Provider.Ddl.BackupColumn));
        var order = table.PrimaryKey.Count > 0 ? " ORDER BY " + string.Join(", ", table.PrimaryKey.Select(dialect.QuoteIdentifier)) : "";
        var spec = new CommandSpec($"SELECT {columns} FROM {dialect.QuoteTable(table.Name, table.Schema)}{order}", [], TimeSpan.FromHours(1));
        if (_db.Transaction is { } tx)
        {
            var context = new CL.Data.Pipeline.CommandContext(_db, spec, CL.Data.Pipeline.CommandKind.Query, ct);
            return tx.ExecuteAsync(spec, path, WriteFileAsync, ct, context);
        }
        return _db.Executor.ExecuteAsync(_db.Primary, spec, path, WriteFileAsync, null, null, ct);
    }

    private static async ValueTask<long> WriteFileAsync(DbCommand cmd, RowsFile file, CancellationToken token)
    {
        var reader = await cmd.ExecuteReaderAsync(CommandBehavior.SequentialAccess, token).ConfigureAwait(false);
        await using var readerLifetime = reader.ConfigureAwait(false);
        var (stream, hash, cipher) = file.Create();
        await using var streamLifetime = stream.ConfigureAwait(false);
        var json = new Utf8JsonWriter(stream, new JsonWriterOptions { SkipValidation = true });
        await using var jsonLifetime = json.ConfigureAwait(false);
        var newline = "\n"u8.ToArray();

        json.WriteStartObject();
        json.WriteStartArray("columns");
        for (var i = 0; i < reader.FieldCount; i++) json.WriteStringValue(reader.GetName(i));
        json.WriteEndArray();
        var types = new string[reader.FieldCount];
        json.WriteStartArray("types");
        for (var i = 0; i < reader.FieldCount; i++) json.WriteStringValue(types[i] = TypeCode(reader.GetFieldType(i)));
        json.WriteEndArray();
        json.WriteEndObject();
        await json.FlushAsync(token).ConfigureAwait(false);
        stream.Write(newline);
        json.Reset();

        long rows = 0;
        while (await reader.ReadAsync(token).ConfigureAwait(false))
        {
            json.WriteStartArray();
            for (var i = 0; i < reader.FieldCount; i++) WriteCell(json, reader.GetValue(i), types[i]);   // each column read once (sequential access)
            json.WriteEndArray();
            await json.FlushAsync(token).ConfigureAwait(false);
            stream.Write(newline);
            json.Reset();
            rows++;
        }
        cipher?.Complete();
        await hash.FlushAsync(token).ConfigureAwait(false);
        file.Sha256 = hash.Finish();
        return rows;
    }

    /// <summary>
    /// Writes a value of the column's declared type plainly, and any other type (SQLite stores values of mixed
    /// types in one column) as <c>{"t": type, "v": value}</c>.
    /// </summary>
    private static void WriteCell(Utf8JsonWriter json, object? value, string columnType)
    {
        if (value is null or DBNull || TypeCode(value.GetType()) == columnType)
        {
            WriteValue(json, value);
            return;
        }
        json.WriteStartObject();
        json.WriteString("t", TypeCode(value.GetType()));
        json.WritePropertyName("v");
        WriteValue(json, value);
        json.WriteEndObject();
    }

    private static void WriteValue(Utf8JsonWriter json, object? value)
    {
        switch (value)
        {
            case null or DBNull: json.WriteNullValue(); break;
            case bool b: json.WriteBooleanValue(b); break;
            case byte or sbyte or short or ushort or int or uint or long:
                json.WriteNumberValue(Convert.ToInt64(value, CultureInfo.InvariantCulture)); break;
            case ulong u: json.WriteStringValue(u.ToString(CultureInfo.InvariantCulture)); break;
            case decimal m: json.WriteStringValue(m.ToString(CultureInfo.InvariantCulture)); break;
            case double d: json.WriteStringValue(d.ToString("R", CultureInfo.InvariantCulture)); break;
            case float f: json.WriteStringValue(f.ToString("R", CultureInfo.InvariantCulture)); break;
            case byte[] bytes: json.WriteBase64StringValue(bytes); break;
            case Guid g: json.WriteStringValue(g); break;
            case DateTime dt: json.WriteStringValue(dt.ToString("O", CultureInfo.InvariantCulture)); break;
            case DateTimeOffset dto: json.WriteStringValue(dto.ToString("O", CultureInfo.InvariantCulture)); break;
            case DateOnly date: json.WriteStringValue(date.ToString("O", CultureInfo.InvariantCulture)); break;
            case TimeOnly time: json.WriteStringValue(time.ToString("O", CultureInfo.InvariantCulture)); break;
            case TimeSpan span: json.WriteStringValue(span.ToString("c", CultureInfo.InvariantCulture)); break;
            case var other: json.WriteStringValue(Convert.ToString(other, CultureInfo.InvariantCulture)); break;
        }
    }

    private static string TypeCode(Type type) => type switch
    {
        _ when type == typeof(bool) => "bool",
        _ when type == typeof(byte) => "u8",
        _ when type == typeof(sbyte) => "i8",
        _ when type == typeof(short) => "i16",
        _ when type == typeof(ushort) => "u16",
        _ when type == typeof(int) => "i32",
        _ when type == typeof(uint) => "u32",
        _ when type == typeof(long) => "i64",
        _ when type == typeof(ulong) => "u64",
        _ when type == typeof(decimal) => "decimal",
        _ when type == typeof(double) => "f64",
        _ when type == typeof(float) => "f32",
        _ when type == typeof(byte[]) => "bytes",
        _ when type == typeof(Guid) => "guid",
        _ when type == typeof(DateTime) => "datetime",
        _ when type == typeof(DateTimeOffset) => "datetimeoffset",
        _ when type == typeof(DateOnly) => "date",
        _ when type == typeof(TimeOnly) => "time",
        _ when type == typeof(TimeSpan) => "timespan",
        _ => "string",
    };

    // ── Reading rows ────────────────────────────────────────────────────────

    /// <summary>One table of a restore, planned before anything is dropped.</summary>
    /// <param name="Entry">The manifest entry.</param>
    /// <param name="Definition">The table to create.</param>
    /// <param name="Create">The statements that create it.</param>
    /// <param name="File">The rows file.</param>
    /// <param name="Columns">The table column of each value in a row; null for a value that is not inserted.</param>
    /// <param name="Types">The type code of each value in a row.</param>
    /// <param name="ForeignKeys">The statements that add its foreign keys once every table is filled.</param>
    private sealed record RestoreTable(BackupTable Entry, TableSchema Definition, IReadOnlyList<string> Create, RowsFile File, ColumnSchema?[] Columns, string[] Types,
        IReadOnlyList<string> ForeignKeys);

    /// <summary>
    /// Plans one table: generates its DDL and reads the header of its rows file. With <paramref name="verifyRows"/> every
    /// row is parsed as well (providers whose restore cannot be rolled back).
    /// </summary>
    private async ValueTask<Result<RestoreTable>> PlanAsync(BackupTable entry, RowsFile file, bool verifyRows, CancellationToken ct)
    {
        try
        {
            return await PlanRowsAsync(entry, file, verifyRows, ct).ConfigureAwait(false);
        }
        catch (InvalidDataException ex)
        {
            return DataErrors.Validation($"'{file.Path}' cannot be read: {ex.Message}");
        }
    }

    private async ValueTask<Result<RestoreTable>> PlanRowsAsync(BackupTable entry, RowsFile file, bool verifyRows, CancellationToken ct)
    {
        var path = file.Path;
        var ddl = _db.Provider.Ddl;
        // A unique index of a backup that did not record its NULL filter gets the filter table sync gives it (rows without a
        // value are not compared); otherwise two such rows could not be restored on SQL Server.
        var definition = entry.Definition with
        {
            Indexes = entry.Definition.Indexes.Select(i => i.Unique && !i.UniqueConstraint && !i.NullFilterKnown
                ? i with { NullableColumns = i.Columns.Where(c => entry.Definition.Column(c) is { Nullable: true }).ToArray() }
                : i).ToArray(),
        };
        // Foreign keys are added after every table is filled: rows of a table that references itself, or of tables that
        // reference each other, cannot be loaded in an order that satisfies the keys. SQLite declares them inside CREATE
        // TABLE and checks them before the commit instead.
        var deferKeys = !ddl.DeferredRestoreForeignKeys && definition.ForeignKeys.Count > 0;
        IReadOnlyList<string> create;
        List<string> foreignKeys = [];
        try
        {
            create = ddl.Generate(new CreateTableChange(deferKeys ? definition with { ForeignKeys = [] } : definition));
            if (deferKeys)
                foreach (var fk in definition.ForeignKeys)
                    foreignKeys.AddRange(ddl.Generate(new AddForeignKeyChange(definition.Name, definition.Schema, fk, definition)));
        }
        catch (SqlRenderException ex) { return DataErrors.Validation($"Table '{entry.Table}' of the backup cannot be created: {ex.Message}"); }

        if (!File.Exists(path)) return DataErrors.NotFound($"Backup rows file '{path}' is missing.");
        // A link would be read from wherever it points, outside the backup directory.
        if (new FileInfo(path).LinkTarget is not null) return DataErrors.Validation($"Backup rows file '{path}' is a link; a backup holds plain files.");
        if (entry.Sha256 is { } expected)
        {
            var actual = await BackupCrypto.HashFileAsync(path, ct).ConfigureAwait(false);
            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                return DataErrors.Validation($"'{path}' does not match the SHA-256 the manifest records for table '{entry.Table}'. The backup is damaged or was changed.");
        }
        using var lines = file.Open();
        var headerLine = await lines.ReadLineAsync(ct).ConfigureAwait(false);
        if (headerLine is null) return DataErrors.Validation($"'{path}' is empty.");
        string[] names;
        string[] types;
        try
        {
            using var header = JsonDocument.Parse(headerLine);
            names = header.RootElement.GetProperty("columns").EnumerateArray().Select(e => e.GetString() ?? "").ToArray();
            types = header.RootElement.GetProperty("types").EnumerateArray().Select(e => e.GetString() ?? "string").ToArray();
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return DataErrors.Validation($"'{path}' does not start with a rows header.", ex.Message);
        }
        if (names.Length != types.Length) return DataErrors.Validation($"'{path}' lists {names.Length} columns and {types.Length} types.");

        // The header is the table's column list, as the backup wrote it: a file that leaves a column out (or lists none)
        // would restore rows without those values and still count them.
        var columns = new ColumnSchema?[names.Length];
        HashSet<ColumnSchema> listed = new(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < names.Length; i++)
        {
            if (definition.Column(names[i]) is not { } column)
                return DataErrors.Validation($"'{path}' has a column '{names[i]}' that table '{entry.Table}' of the backup does not have.");
            if (!listed.Add(column)) return DataErrors.Validation($"'{path}' lists column '{names[i]}' twice.");
            columns[i] = ddl.Insertable(column) ? column : null;   // the database fills it (rowversion)
        }
        if (definition.Columns.FirstOrDefault(c => !listed.Contains(c)) is { } missing)
            return DataErrors.Validation($"'{path}' has no column '{missing.Name}', which table '{entry.Table}' of the backup has.");
        if (entry.Rows > 0 && !columns.Any(c => c is not null))
            return DataErrors.Validation($"Table '{entry.Table}' has no column a restore can write; its {entry.Rows} rows cannot be restored.");

        if (verifyRows)
        {
            var number = 1;
            long rows = 0;
            while (await lines.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
            {
                number++;
                if (line.Length == 0) continue;
                var row = ParseRow(line, types);
                if (row.IsFailure) return DataErrors.Validation($"'{path}', line {number}: {row.Error!.Message}", row.Error.Details);
                rows++;
            }
            if (rows != entry.Rows) return WrongRowCount(entry, path, rows);
        }
        return new RestoreTable(entry, definition, create, file, columns, types, foreignKeys);
    }

    /// <summary>A rows file that ends early (or was appended to) must not pass for the table that was backed up.</summary>
    private static Error WrongRowCount(BackupTable entry, string path, long rows) =>
        DataErrors.Validation($"'{path}' holds {rows} row(s); the manifest lists {entry.Rows} for table '{entry.Table}'. The backup is incomplete or was changed.");

    private static Result<object?[]> ParseRow(string line, string[] types)
    {
        try
        {
            using var row = JsonDocument.Parse(line);
            if (row.RootElement.ValueKind != JsonValueKind.Array) return DataErrors.Validation("The row is not a JSON array.");
            // Exactly one value per column: a short row would be filled with NULLs, a long one silently cut.
            if (row.RootElement.GetArrayLength() != types.Length)
                return DataErrors.Validation($"The row has {row.RootElement.GetArrayLength()} value(s); the file's header lists {types.Length} column(s).");
            var values = new object?[types.Length];
            var c = 0;
            foreach (var element in row.RootElement.EnumerateArray())
            {
                var parsed = Parse(element, types[c]);
                if (parsed.IsFailure) return parsed.Error!;
                values[c++] = parsed.Value;
            }
            return values;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return DataErrors.Validation("The row is not a JSON array.", ex.Message);
        }
    }

    /// <summary>Inserts the rows of <paramref name="table"/> through <paramref name="db"/>, which is bound to a transaction.</summary>
    private async ValueTask<Result> FillAsync(Database db, RestoreTable table, CancellationToken ct)
    {
        try
        {
            return await FillRowsAsync(db, table, ct).ConfigureAwait(false);
        }
        catch (InvalidDataException ex)
        {
            return DataErrors.Validation($"'{table.File.Path}' cannot be read: {ex.Message}");
        }
    }

    private async ValueTask<Result> FillRowsAsync(Database db, RestoreTable table, CancellationToken ct)
    {
        var provider = _db.Provider;
        var dialect = provider.Dialect;
        var ddl = provider.Ddl;
        var entry = table.Entry;
        var target = dialect.QuoteTable(table.Definition.Name, table.Definition.Schema);   // the staging table, where a restore stages
        var inserted = Enumerable.Range(0, table.Columns.Length).Where(i => table.Columns[i] is not null).ToArray();
        var columnList = string.Join(", ", inserted.Select(i => dialect.QuoteIdentifier(table.Columns[i]!.Name)));
        var perStatement = Math.Clamp((provider.Capabilities.ParameterLimit - 1) / Math.Max(1, inserted.Length), 1, 500);

        var hasIdentity = table.Definition.Columns.Any(c => c.Identity);
        if (hasIdentity)
            foreach (var statement in ddl.IdentityInsertSetup(table.Definition))
            {
                var set = await db.ExecuteSqlAsync(SqlText.Raw(statement), ct).ConfigureAwait(false);
                if (set.IsFailure) return set.Error!;
            }

        List<object?[]> pending = [];
        async ValueTask<Result> FlushAsync()
        {
            if (pending.Count == 0) return Result.Success();
            var sql = new StringBuilder("INSERT INTO ").Append(target).Append(" (").Append(columnList).Append(") VALUES ");
            List<SqlParameterValue> parameters = new(pending.Count * inserted.Length);
            for (var r = 0; r < pending.Count; r++)
            {
                if (r > 0) sql.Append(", ");
                sql.Append('(');
                for (var c = 0; c < inserted.Length; c++)
                {
                    if (c > 0) sql.Append(", ");
                    sql.Append(ddl.RestoreValue(table.Columns[inserted[c]]!, dialect.ParameterName(parameters.Count)));
                    parameters.Add(SqlParameterValue.ForColumn(pending[r][inserted[c]], null));
                }
                sql.Append(')');
            }
            pending.Clear();
            var done = await db.ExecuteSpecAsync(new CommandSpec(sql.ToString(), parameters), "insert", entry.Table, ct).ConfigureAwait(false);
            return done.IsFailure ? done.Error! : Result.Success();
        }

        using (var lines = table.File.Open(out var hash))
        {
            await lines.ReadLineAsync(ct).ConfigureAwait(false);   // the header, read when the restore was planned
            long rows = 0;
            var number = 1;
            while (await lines.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
            {
                number++;
                if (line.Length == 0) continue;
                var row = ParseRow(line, table.Types);
                if (row.IsFailure) return DataErrors.Validation($"'{table.File.Path}', line {number}: {row.Error!.Message}", row.Error.Details);
                rows++;
                if (inserted.Length == 0) continue;
                pending.Add(row.Value!);
                if (pending.Count >= perStatement)
                {
                    var flushed = await FlushAsync().ConfigureAwait(false);
                    if (flushed.IsFailure) return flushed.Error!;
                }
            }
            var last = await FlushAsync().ConfigureAwait(false);
            if (last.IsFailure) return last.Error!;
            // Checked again while filling (the file can change after it was planned); the caller's transaction rolls back.
            if (rows != entry.Rows) return WrongRowCount(entry, table.File.Path, rows);
            if (entry.Sha256 is { } expected && !string.Equals(hash.Finish(), expected, StringComparison.OrdinalIgnoreCase))
                return DataErrors.Validation($"'{table.File.Path}' changed while it was being restored: it no longer matches the SHA-256 the manifest records for table '{entry.Table}'.");
        }

        if (hasIdentity)
            foreach (var statement in ddl.IdentityInsertTeardown(table.Definition, entry.IdentityHighWater))
            {
                var reset = await db.ExecuteSqlAsync(SqlText.Raw(statement), ct).ConfigureAwait(false);
                if (reset.IsFailure) return reset.Error!;
            }
        return Result.Success();
    }

    private static Result<object?> Parse(JsonElement element, string type)
    {
        if (element.ValueKind == JsonValueKind.Null) return Result<object?>.Success(null);
        if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty("t", out var tag) && element.TryGetProperty("v", out var tagged))
            return Parse(tagged, tag.GetString() ?? "string");
        try
        {
            object? value = type switch
            {
                "bool" => element.GetBoolean(),
                // The typed readers refuse a number outside the type's range (a narrowing cast would wrap it).
                "u8" => element.GetByte(),
                "i8" => element.GetSByte(),
                "i16" => element.GetInt16(),
                "u16" => element.GetUInt16(),
                "i32" => element.GetInt32(),
                "u32" => element.GetUInt32(),
                "i64" => element.GetInt64(),
                "u64" => ulong.Parse(element.GetString()!, CultureInfo.InvariantCulture),
                "decimal" => decimal.Parse(element.GetString()!, NumberStyles.Float, CultureInfo.InvariantCulture),
                "f64" => double.Parse(element.GetString()!, NumberStyles.Float, CultureInfo.InvariantCulture),
                "f32" => float.Parse(element.GetString()!, NumberStyles.Float, CultureInfo.InvariantCulture),
                "bytes" => element.GetBytesFromBase64(),
                "guid" => element.GetGuid(),
                "datetime" => DateTime.Parse(element.GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                "datetimeoffset" => DateTimeOffset.Parse(element.GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                "date" => DateOnly.Parse(element.GetString()!, CultureInfo.InvariantCulture),
                "time" => TimeOnly.Parse(element.GetString()!, CultureInfo.InvariantCulture),
                "timespan" => TimeSpan.ParseExact(element.GetString()!, "c", CultureInfo.InvariantCulture),
                _ => element.GetString(),
            };
            return Result<object?>.Success(value);
        }
        catch (Exception ex) when (ex is FormatException or InvalidOperationException or OverflowException)
        {
            return DataErrors.Validation($"Backup value '{element}' is not a valid {type}.", ex.Message);
        }
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    /// <summary>Referenced tables first (foreign keys among the backed-up tables).</summary>
    private Result<List<TableSchema>> DependencyOrder(List<TableSchema> tables)
    {
        // Tables are told apart by identity: names that differ only by case (PostgreSQL "Users" and users) or only by
        // schema are different tables.
        List<TableSchema> ordered = [];
        HashSet<TableSchema> visiting = new(ReferenceEqualityComparer.Instance);
        HashSet<TableSchema> done = new(ReferenceEqualityComparer.Instance);
        TableSchema? Referenced(TableSchema from, ForeignKeySchema fk)
        {
            var schema = fk.ReferencedSchema ?? from.Schema;
            var sameSchema = tables.Where(t => t.Schema is null || schema is null || string.Equals(t.Schema, schema, StringComparison.Ordinal)).ToList();
            return sameSchema.FirstOrDefault(t => string.Equals(t.Name, fk.ReferencedTable, StringComparison.Ordinal))
                ?? (sameSchema.Where(t => string.Equals(t.Name, fk.ReferencedTable, StringComparison.OrdinalIgnoreCase)).ToList() is [var only] ? only : null);
        }
        bool Visit(TableSchema table)
        {
            if (done.Contains(table)) return true;
            if (!visiting.Add(table)) return true;   // a cycle (or a self-reference): the keys are added after the rows
            foreach (var fk in table.ForeignKeys)
                if (Referenced(table, fk) is { } referenced && !Visit(referenced)) return false;
            visiting.Remove(table);
            done.Add(table);
            ordered.Add(table);
            return true;
        }
        foreach (var table in tables)
            if (!Visit(table))
                return DataErrors.Unsupported($"Logical restore cannot load foreign-key cycles on {_db.Provider.Name} (table '{table.Name}'). Use a native backup.");
        return ordered;
    }

    // A backup holds every row of its tables in plain text: only the account that wrote it may read it. Windows files
    // inherit the directory's access list instead.
    private static FileStream CreatePrivate(string path)
    {
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return new FileStream(path, options);
    }

    private static void CreatePrivateDirectory(string directory)
    {
        if (OperatingSystem.IsWindows() || Directory.Exists(directory)) Directory.CreateDirectory(directory);
        else Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private static string SafeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(name.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray());
    }
}
