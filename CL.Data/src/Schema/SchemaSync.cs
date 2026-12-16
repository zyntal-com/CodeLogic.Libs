using CL.Data.Errors;
using CL.Data.Events;
using CL.Data.Execution;
using CL.Data.Mapping;
using CL.Data.Sql;
using SqlKit = CL.Data.Sql.Sql;
using CodeLogic.Core.Results;

namespace CL.Data.Schema;

/// <summary>What table sync did with one table.</summary>
public enum TableSyncOutcome
{
    /// <summary>The model's fingerprint matched the last sync; the database was not inspected.</summary>
    Unchanged,
    /// <summary>The table already matched the model.</summary>
    UpToDate,
    /// <summary>The table was created.</summary>
    Created,
    /// <summary>Changes were applied.</summary>
    Altered,
    /// <summary>Some changes are not allowed by the sync level and were left pending (drift).</summary>
    Drift,
}

/// <summary>The result for one table.</summary>
/// <param name="Table">Table name (schema-qualified when the provider has schemas).</param>
/// <param name="Outcome">What happened.</param>
/// <param name="Applied">Changes applied.</param>
/// <param name="Pending">Changes left pending (drift).</param>
public sealed record TableSyncResult(string Table, TableSyncOutcome Outcome, IReadOnlyList<string> Applied, IReadOnlyList<string> Pending);

/// <summary>The result of a sync run.</summary>
/// <param name="Tables">Per-table results, in the order they were synced.</param>
public sealed record SchemaSyncReport(IReadOnlyList<TableSyncResult> Tables)
{
    /// <summary>True when any table has pending changes.</summary>
    public bool HasDrift => Tables.Any(t => t.Outcome == TableSyncOutcome.Drift);
}

/// <summary>Options for one sync run.</summary>
public sealed record SchemaSyncOptions
{
    /// <summary>Inspect every table even when its fingerprint matches the last sync.</summary>
    public bool Force { get; init; }

    /// <summary>Overrides the connection's sync level for this run.</summary>
    public SchemaSyncLevel? Level { get; init; }

    /// <summary>How long to wait for another process's sync to finish.</summary>
    public TimeSpan LockTimeout { get; init; } = TimeSpan.FromSeconds(60);
}

/// <summary>
/// Brings tables in line with their entity models. Per table: build the desired schema, skip it when its
/// fingerprint matches the last sync, otherwise read the table from the catalog, plan the changes and apply the
/// ones the sync level allows. Changes outside the level are reported as drift
/// (<see cref="SchemaDriftDetectedEvent"/>). Runs under an advisory lock so only one process syncs at a time,
/// applies each table's changes in one transaction where the database supports transactional DDL, and records
/// fingerprints in <c>cl_data_schema</c>.
/// </summary>
public sealed class SchemaSync
{
    /// <summary>Name of the table that stores the fingerprint of each synced table.</summary>
    public const string StateTable = "cl_data_schema";

    private const string LockName = "cl_data_schema_sync";
    private readonly Database _db;

    internal SchemaSync(Database db) => _db = db;

    /// <summary>Syncs the table of <typeparamref name="T"/>.</summary>
    public ValueTask<Result<SchemaSyncReport>> SyncAsync<T>(SchemaSyncOptions? options = null, CancellationToken ct = default)
    {
        var accessor = EntityAccessorRegistry.Get<T>();
        return accessor.IsFailure
            ? ValueTask.FromResult<Result<SchemaSyncReport>>(accessor.Error!)
            : SyncAsync([accessor.Value!.Map], options, ct);
    }

    /// <summary>
    /// Syncs the tables of <paramref name="maps"/>. Tables referenced by foreign keys are synced before the tables
    /// that reference them.
    /// </summary>
    public async ValueTask<Result<SchemaSyncReport>> SyncAsync(IReadOnlyList<EntityMap> maps, SchemaSyncOptions? options = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(maps);
        options ??= new SchemaSyncOptions();
        var level = options.Level ?? _db.Config.EffectiveSyncLevel;
        var provider = _db.Provider;
        if (provider.Introspector is not { } introspector) return DataErrors.Unsupported($"{provider.Name} has no schema introspector.");

        // One process at a time: the lock lives on its own connection for the whole run.
        var acquired = await SystemTables.LockAsync(_db, LockName, options.LockTimeout, ct).ConfigureAwait(false);
        if (acquired.IsFailure) return acquired.Error!;
        var held = acquired.Value!;

        try
        {
            var state = await LoadStateAsync(introspector, ct).ConfigureAwait(false);
            if (state.IsFailure) return state.Error!;

            List<TableSyncResult> results = [];
            List<DeferredKeys> deferred = [];
            var ordered = Order(maps, _db.NamingPolicy, _db.Provider.GetDefaultSchema(_db.Config));
            var later = ordered.Select(TableKey).ToHashSet();
            foreach (var map in ordered)
            {
                later.Remove(TableKey(map));
                var result = await SyncTableAsync(map, level, options.Force, state.Value!, introspector, later, deferred, ct).ConfigureAwait(false);
                if (result.IsFailure) return result.Error!;
                results.Add(result.Value!);
            }
            // Every table exists now: add the keys that close a cycle. Until then the tables' fingerprints are not recorded,
            // so a sync that stops before this point is completed by the next one.
            foreach (var keys in deferred)
            {
                var added = await ApplyAsync(keys.Table, keys.Changes, null, ct).ConfigureAwait(false);
                if (added.IsFailure) return added.Error!;
                if (keys.Fingerprint is null) continue;
                var saved = await SaveStateAsync(keys.Table, keys.Fingerprint, ct).ConfigureAwait(false);
                if (saved.IsFailure) return saved.Error!;
            }
            return new SchemaSyncReport(results);
        }
        finally
        {
            await held.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Foreign keys of one table that wait until the table they reference exists.</summary>
    /// <param name="Table">State key of the table.</param>
    /// <param name="Changes">The keys to add.</param>
    /// <param name="Fingerprint">Recorded once they are added; null when the table has pending changes.</param>
    private sealed record DeferredKeys(string Table, IReadOnlyList<SchemaChange> Changes, string? Fingerprint);

    private (string? Schema, string Table) TableKey(EntityMap map) =>
        (_db.Provider.Capabilities.Schemas ? map.Schema ?? _db.Provider.GetDefaultSchema(_db.Config) : null, map.GetNames(_db.NamingPolicy).Table);

    /// <summary>
    /// Splits off the foreign keys of <paramref name="changes"/> that reference one of the tables in <paramref name="later"/>,
    /// which are created after this one (tables that reference each other have no order without such a key). Nothing is
    /// split where a key may reference a table that does not exist yet (SQLite).
    /// </summary>
    internal static (IReadOnlyList<SchemaChange> Now, IReadOnlyList<SchemaChange> Deferred) SplitForwardKeys(DdlGenerator ddl,
        IReadOnlyList<SchemaChange> changes, IReadOnlySet<(string? Schema, string Table)> later)
    {
        if (later.Count == 0 || ddl.DeferredRestoreForeignKeys) return (changes, []);
        bool Forward(string? schema, ForeignKeySchema fk) => later.Contains((fk.ReferencedSchema ?? schema, fk.ReferencedTable));
        List<SchemaChange> now = [];
        List<SchemaChange> deferred = [];
        foreach (var change in changes)
        {
            switch (change)
            {
                case AddForeignKeyChange add when Forward(add.Schema, add.ForeignKey):
                    deferred.Add(add);
                    break;
                case CreateTableChange { Definition: var table } when table.ForeignKeys.Any(fk => Forward(table.Schema, fk)):
                    now.Add(new CreateTableChange(table with { ForeignKeys = table.ForeignKeys.Where(fk => !Forward(table.Schema, fk)).ToArray() }));
                    deferred.AddRange(table.ForeignKeys.Where(fk => Forward(table.Schema, fk)).Select(fk => new AddForeignKeyChange(table.Name, table.Schema, fk, table)));
                    break;
                default:
                    now.Add(change);
                    break;
            }
        }
        return (now, deferred);
    }

    /// <summary>Plans the changes for <typeparamref name="T"/> at <paramref name="level"/> without applying anything (drift checks).</summary>
    public async ValueTask<Result<SchemaPlan>> PlanAsync<T>(SchemaSyncLevel level = SchemaSyncLevel.Full, CancellationToken ct = default)
    {
        var accessor = EntityAccessorRegistry.Get<T>();
        if (accessor.IsFailure) return accessor.Error!;
        if (_db.Provider.Introspector is not { } introspector) return DataErrors.Unsupported($"{_db.Provider.Name} has no schema introspector.");
        var desired = SchemaBuilder.FromMap(accessor.Value!.Map, _db.Provider, _db.Config);
        if (desired.IsFailure) return desired.Error!;
        var actual = await introspector.ReadTableAsync(_db, desired.Value!.Name, desired.Value.Schema, ct).ConfigureAwait(false);
        if (actual.IsFailure) return actual.Error!;
        return SchemaDiff.Compare(desired.Value, actual.Value, level);
    }

    /// <summary>Scripts the changes for <typeparamref name="T"/> at <paramref name="level"/>; see <see cref="ScriptAsync(IReadOnlyList{EntityMap}, SchemaSyncLevel, CancellationToken)"/>.</summary>
    public ValueTask<Result<SchemaScript>> ScriptAsync<T>(SchemaSyncLevel level = SchemaSyncLevel.Full, CancellationToken ct = default)
    {
        var accessor = EntityAccessorRegistry.Get<T>();
        return accessor.IsFailure
            ? ValueTask.FromResult<Result<SchemaScript>>(accessor.Error!)
            : ScriptAsync([accessor.Value!.Map], level, ct);
    }

    /// <summary>
    /// Compares the tables of <paramref name="maps"/> with the database and returns the DDL that would bring them in line
    /// at <paramref name="level"/>, without running it: the statements table sync would run, in the same order
    /// (referenced tables first). Use it to generate reviewed migration scripts from the models against a copy of
    /// production; an empty script means the database matches the models. Changes outside the level are listed as
    /// pending. Takes no lock and writes nothing (not even the state table).
    /// </summary>
    public async ValueTask<Result<SchemaScript>> ScriptAsync(IReadOnlyList<EntityMap> maps, SchemaSyncLevel level = SchemaSyncLevel.Full, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(maps);
        var provider = _db.Provider;
        if (provider.Introspector is not { } introspector) return DataErrors.Unsupported($"{provider.Name} has no schema introspector.");
        var ddl = provider.Ddl;

        List<SchemaScriptTable> tables = [];
        List<SchemaScriptTable> closing = [];
        var ordered = Order(maps, _db.NamingPolicy, _db.Provider.GetDefaultSchema(_db.Config));
        var later = ordered.Select(TableKey).ToHashSet();
        foreach (var map in ordered)
        {
            later.Remove(TableKey(map));
            var desired = SchemaBuilder.FromMap(map, provider, _db.Config);
            if (desired.IsFailure) return desired.Error!;
            var actual = await introspector.ReadTableAsync(_db, desired.Value!.Name, desired.Value.Schema, ct).ConfigureAwait(false);
            if (actual.IsFailure) return actual.Error!;
            var plan = SchemaDiff.Compare(desired.Value, actual.Value, level);
            if (plan.IsEmpty) continue;
            var key = desired.Value.Schema is null ? desired.Value.Name : desired.Value.Schema + "." + desired.Value.Name;
            var (now, deferred) = SplitForwardKeys(ddl, plan.Apply, later);
            try
            {
                if (now.Count > 0 || plan.Pending.Count > 0)
                    tables.Add(new SchemaScriptTable(key, now, plan.Pending, ddl.GenerateAll(now, actual.Value)));
                if (deferred.Count > 0) closing.Add(new SchemaScriptTable(key, deferred, [], ddl.GenerateAll(deferred)));
            }
            catch (SqlRenderException ex) { return DataErrors.Unsupported(ex.Message); }
        }
        return new SchemaScript(provider.Name, level, ddl.SessionSetup, ddl.SessionTeardown, [.. tables, .. closing]);
    }

    private async ValueTask<Result<TableSyncResult>> SyncTableAsync(EntityMap map, SchemaSyncLevel level, bool force,
        Dictionary<string, string> state, SchemaIntrospector introspector, IReadOnlySet<(string? Schema, string Table)> later,
        List<DeferredKeys> deferred, CancellationToken ct)
    {
        var desiredResult = SchemaBuilder.FromMap(map, _db.Provider, _db.Config);
        if (desiredResult.IsFailure) return desiredResult.Error!;
        var desired = desiredResult.Value!;
        var key = desired.Schema is null ? desired.Name : desired.Schema + "." + desired.Name;
        var fingerprint = SchemaBuilder.Fingerprint(desired);
        if (!force && state.TryGetValue(key, out var known) && known == fingerprint)
            return new TableSyncResult(key, TableSyncOutcome.Unchanged, [], []);

        var actual = await introspector.ReadTableAsync(_db, desired.Name, desired.Schema, ct).ConfigureAwait(false);
        if (actual.IsFailure) return actual.Error!;
        var plan = SchemaDiff.Compare(desired, actual.Value, level);

        if (actual.Value is not null && _db.Config.BackupDirectory is { Length: > 0 } backupRoot
            && plan.Apply.Any(c => c is DropColumnChange or AlterColumnChange))
        {
            // Changes that can lose data run only after the table's rows are safely on disk.
            var folder = Path.Combine(backupRoot, $"{_db.Options.Time.GetUtcNow():yyyyMMdd-HHmmss}-{key.Replace('.', '_')}");
            var backup = await _db.Backup.BackupAsync(folder, [desired.Name], desired.Schema, ct).ConfigureAwait(false);
            if (backup.IsFailure) return DataErrors.SchemaSyncFailed(key, $"backup to '{folder}' failed; nothing was changed", backup.Error);
        }

        var (immediate, forward) = SplitForwardKeys(_db.Provider.Ddl, plan.Apply, later);
        if (forward.Count > 0) deferred.Add(new DeferredKeys(key, forward, plan.Pending.Count == 0 ? fingerprint : null));
        if (immediate.Count > 0)
        {
            var applied = await ApplyAsync(key, immediate, actual.Value, ct).ConfigureAwait(false);
            if (applied.IsFailure) return applied.Error!;
        }

        var appliedText = plan.Apply.Select(c => c.Describe()).ToArray();
        var pendingText = plan.Pending.Select(c => c.Describe()).ToArray();
        var now = _db.Options.Time.GetUtcNow();
        if (plan.Apply.Count > 0)
            _db.Publish(new SchemaSyncedEvent(_db.Name, _db.Provider.Name, now, key, actual.Value is null, plan.Apply.Count));

        if (plan.Pending.Count > 0)
        {
            // Forget any earlier fingerprint: the table does not match its model, so the next sync must look again.
            if (state.Remove(key))
            {
                var forgotten = await _db.ExecuteSqlAsync($"DELETE FROM {Table()} WHERE {SqlKit.Identifier("table_name")} = {key}", ct).ConfigureAwait(false);
                if (forgotten.IsFailure) return forgotten.Error!;
            }
            _db.Publish(new SchemaDriftDetectedEvent(_db.Name, _db.Provider.Name, now, key, pendingText));
            return new TableSyncResult(key, TableSyncOutcome.Drift, appliedText, pendingText);
        }

        if (forward.Count == 0)
        {
            var saved = await SaveStateAsync(key, fingerprint, ct).ConfigureAwait(false);
            if (saved.IsFailure) return saved.Error!;
        }
        state[key] = fingerprint;
        var outcome = actual.Value is null ? TableSyncOutcome.Created : plan.Apply.Count > 0 ? TableSyncOutcome.Altered : TableSyncOutcome.UpToDate;
        return new TableSyncResult(key, outcome, appliedText, []);
    }

    /// <summary>Applies one table's changes on a single session, in a transaction where DDL is transactional.</summary>
    private async ValueTask<Result> ApplyAsync(string table, IReadOnlyList<SchemaChange> changes, TableSchema? actual, CancellationToken ct)
    {
        var ddl = _db.Provider.Ddl;
        IReadOnlyList<string> statements;
        try { statements = ddl.GenerateAll(changes, actual); }
        catch (SqlRenderException ex) { return DataErrors.Unsupported(ex.Message); }
        var opened = await DataSession.OpenAsync(_db, ct).ConfigureAwait(false);
        if (opened.IsFailure) return opened.Error!;
        var session = opened.Value!;
        await using var sessionLifetime = session.ConfigureAwait(false);

        foreach (var statement in ddl.SessionSetup)
        {
            var setup = await session.ExecuteAsync(SqlText.Raw(statement), ct).ConfigureAwait(false);
            if (setup.IsFailure) return DataErrors.SchemaSyncFailed(table, statement, setup.Error);
        }

        try
        {
            if (ddl.TransactionalDdl)
            {
                var begun = await session.BeginAsync(ct).ConfigureAwait(false);
                if (begun.IsFailure) return begun.Error!;
            }

            foreach (var statement in statements)
            {
                var executed = await session.ExecuteAsync(SqlText.Raw(statement), ct).ConfigureAwait(false);
                if (executed.IsFailure)
                {
                    await session.RollbackAsync().ConfigureAwait(false);
                    return DataErrors.SchemaSyncFailed(table, statement, executed.Error);
                }
            }

            if (ddl.IntegrityCheckSql is { } check)
            {
                var violations = await session.ReadAsync(SqlText.Raw(check), static _ => 0, ct).ConfigureAwait(false);
                if (violations.IsFailure || violations.Value!.Count > 0)
                {
                    await session.RollbackAsync().ConfigureAwait(false);
                    return DataErrors.SchemaSyncFailed(table, "Rows violate a foreign key after the change; nothing was applied.", violations.IsFailure ? violations.Error : null);
                }
            }

            var committed = await session.CommitAsync(ct).ConfigureAwait(false);
            return committed.IsFailure ? DataErrors.SchemaSyncFailed(table, "commit", committed.Error) : Result.Success();
        }
        finally
        {
            foreach (var statement in ddl.SessionTeardown)
                await session.ExecuteAsync(SqlText.Raw(statement), CancellationToken.None).ConfigureAwait(false);
        }
    }

    // ── State table ─────────────────────────────────────────────────────────

    private async ValueTask<Result<Dictionary<string, string>>> LoadStateAsync(SchemaIntrospector introspector, CancellationToken ct)
    {
        var created = await SystemTables.EnsureAsync(_db, StateDefinition(), ct).ConfigureAwait(false);
        if (created.IsFailure) return created.Error!;
        if (created.Value) return new Dictionary<string, string>(StringComparer.Ordinal);

        var rows = await _db.SqlReadAsync($"SELECT {SqlKit.Identifier("table_name")}, {SqlKit.Identifier("fingerprint")} FROM {Table()}",
            static r => (Table: r.GetString(0), Fingerprint: r.GetString(1)), SqlIntent.ReadPrimary, ct).ConfigureAwait(false);
        if (rows.IsFailure) return rows.Error!;
        return rows.Value!.ToDictionary(r => r.Table, r => r.Fingerprint, StringComparer.Ordinal);
    }

    private async ValueTask<Result> SaveStateAsync(string table, string fingerprint, CancellationToken ct)
    {
        var deleted = await _db.ExecuteSqlAsync($"DELETE FROM {Table()} WHERE {SqlKit.Identifier("table_name")} = {table}", ct).ConfigureAwait(false);
        if (deleted.IsFailure) return deleted.Error!;
        var inserted = await _db.ExecuteSqlAsync(
            $"INSERT INTO {Table()} ({SqlKit.Identifier("table_name")}, {SqlKit.Identifier("fingerprint")}, {SqlKit.Identifier("synced_at")}) VALUES ({table}, {fingerprint}, {_db.Options.Time.GetUtcNow()})",
            ct).ConfigureAwait(false);
        return inserted.IsFailure ? inserted.Error! : Result.Success();
    }

    /// <summary>
    /// Forgets the fingerprint recorded for a table so the next sync inspects it again. Called when the table is dropped:
    /// otherwise a sync would report the missing table as unchanged and never recreate it.
    /// </summary>
    internal async ValueTask<Result> ForgetAsync(string table, string? schema, CancellationToken ct)
    {
        if (_db.Provider.Introspector is not { } introspector) return Result.Success();
        var state = SystemTables.Table(_db, StateTable, [], []);
        var existing = await introspector.ReadTableAsync(_db, state.Name, state.Schema, ct).ConfigureAwait(false);
        if (existing.IsFailure) return existing.Error!;
        if (existing.Value is null) return Result.Success();
        var key = schema is null ? table : schema + "." + table;
        var deleted = await _db.ExecuteSqlAsync($"DELETE FROM {Table()} WHERE {SqlKit.Identifier("table_name")} = {key}", ct).ConfigureAwait(false);
        return deleted.IsFailure ? deleted.Error! : Result.Success();
    }

    private SqlIdentifier Table() => SystemTables.Name(_db, StateTable);

    private TableSchema StateDefinition() => SystemTables.Table(_db, StateTable,
    [
        SystemTables.Column(_db, "table_name", typeof(string), DataType.String, 255),
        SystemTables.Column(_db, "fingerprint", typeof(string), DataType.String, 64),
        SystemTables.Column(_db, "synced_at", typeof(DateTimeOffset), DataType.DateTimeOffset),
    ], ["table_name"]);

    /// <summary>Referenced tables first (foreign keys within the set); otherwise the given order.</summary>
    internal static List<EntityMap> Order(IReadOnlyList<EntityMap> maps, NamingPolicy policy, string? defaultSchema)
    {
        var byType = maps.ToDictionary(m => m.ClrType);
        var named = maps.ToLookup(m => (m.Schema ?? defaultSchema, m.GetNames(policy).Table));
        List<EntityMap> ordered = [];
        HashSet<Type> visiting = [];
        HashSet<Type> done = [];
        void Visit(EntityMap map)
        {
            if (done.Contains(map.ClrType) || !visiting.Add(map.ClrType)) return;   // cycles: keep the given order
            foreach (var fk in map.ForeignKeys)
                if (fk.ReferencedEntity is { } target && target != map.ClrType && byType.TryGetValue(target, out var referenced))
                    Visit(referenced);
            foreach (var fk in map.TableForeignKeys)
                foreach (var target in named[(fk.ReferencedSchema ?? defaultSchema, fk.ReferencedTable)]) Visit(target);
            foreach (var fk in map.ForeignKeys)
                if (fk.ReferencedEntity is null && fk.ReferencedTable is { } name)
                    foreach (var target in named[(defaultSchema, name)]) Visit(target);
            visiting.Remove(map.ClrType);
            done.Add(map.ClrType);
            ordered.Add(map);
        }
        foreach (var map in maps) Visit(map);
        return ordered;
    }
}
