using CL.Data.Errors;
using CL.Data.Mapping;
using CL.Data.Sql;
using CodeLogic.Core.Results;

namespace CL.Data.Writes;

/// <summary>Cache tags used by writes (invalidation) and reads (dependencies).</summary>
public static class DataTags
{
    /// <summary>Tag of everything read from <paramref name="table"/>.</summary>
    public static string Table(string table) => TableOnly(table)[0];

    // The table tag (and the one-tag list most reads and writes carry) is built once per table name. Bounded, should table
    // names ever be made up at run time.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string[]> TableTags = new(StringComparer.Ordinal);

    /// <summary>The list holding only <see cref="Table"/> of <paramref name="table"/>. Shared: never change it.</summary>
    internal static string[] TableOnly(string table)
    {
        if (TableTags.TryGetValue(table, out var tags)) return tags;
        tags = ["table:" + table];
        if (TableTags.Count < 4096) TableTags.TryAdd(table, tags);
        return tags;
    }

    /// <summary>Tag of one row of <paramref name="table"/>.</summary>
    public static string Entity(string table, EntityKey key) => $"entity:{table}:{key}";

    /// <summary>
    /// Tag of every entity-cache entry (key lookup) of <paramref name="table"/>. Key lookups are not tagged with
    /// <see cref="Table"/>, so a write to one row keeps the other rows cached; an invalidation of <see cref="Table"/> without
    /// any <see cref="Entity"/> tag of that table (set-based writes, bulk copy, raw SQL) also drops this tag.
    /// </summary>
    public static string Entities(string table) => "entities:" + table;
}

/// <summary>Options for upserts.</summary>
public sealed record UpsertOptions
{
    /// <summary>Properties whose values identify an existing row; null uses the primary key.</summary>
    public IReadOnlyList<string>? ConflictProperties { get; init; }

    /// <summary>Properties overwritten when the row exists; null overwrites every non-key property.</summary>
    public IReadOnlyList<string>? UpdateProperties { get; init; }

    /// <summary>Properties added to the existing value instead of overwriting it (counters).</summary>
    public IReadOnlyList<string> IncrementProperties { get; init; } = [];

    /// <summary>Insert only when no row with the key exists; leave existing rows unchanged.</summary>
    public bool IgnoreOnConflict { get; init; }
}

/// <summary>
/// Plans entity writes as SQL statements. Every write path goes through here, so auditing (<c>[CreatedAt]</c>,
/// <c>[UpdatedAt]</c>, <c>[CreatedBy]</c>, <c>[UpdatedBy]</c>), optimistic concurrency, tenant stamping and checks,
/// soft delete, identity handling, server-generated columns, batching and cache tags behave the same everywhere.
/// Planning stamps audit, tenant and token values onto the entities.
/// </summary>
public static class WritePlanner
{
    // ── Insert ──────────────────────────────────────────────────────────────

    /// <summary>Plans INSERTs for <paramref name="entities"/>, split into batches that fit the provider's limits.</summary>
    public static Result<IReadOnlyList<WriteCommand>> Insert<T>(IEntityAccessor<T> accessor, IReadOnlyList<T> entities, WriteContext ctx)
    {
        var map = accessor.Map;
        if (!map.IsTable) return DataErrors.Unsupported($"'{map.ClrType.Name}' is a [DataRow] type and cannot be written.");
        if (entities.Count == 0) return Result<IReadOnlyList<WriteCommand>>.Success([]);

        var now = ctx.Time.GetUtcNow();
        foreach (var entity in entities)
            if (Stamp(accessor, entity, ctx, now, insert: true) is { } error) return error;

        var names = map.GetNames(ctx.Policy);
        var table = TableOf(map, names, ctx);
        List<WriteCommand> commands = [];

        // Rows that bring their own identity value and rows that let the server generate it need different column lists.
        var identity = map.Identity;
        IReadOnlyList<(bool Explicit, int[] Rows)> groups = identity is null
            ? [(true, AllRows(entities.Count))]
            : entities.Count == 1
                ? [(!IsDefault(accessor.GetValue(entities[0], identity.Ordinal)), [0])]
                : Enumerable.Range(0, entities.Count).GroupBy(i => !IsDefault(accessor.GetValue(entities[i], identity.Ordinal)))
                    .Select(g => (g.Key, g.ToArray())).ToList();

        foreach (var (explicitIdentity, rows) in groups)
        {
            // The column lists depend only on the entity, the naming policy and whether identities are explicit: built once.
            var shape = InsertShape.For(map, names, explicitIdentity);
            var columns = shape.Columns;
            var generated = shape.Generated;
            var useReturning = generated.Length > 0 && ctx.Capabilities.Returning;
            var perStatement = columns.Length == 0 ? 1 : RowsPerStatement(columns.Length, ctx, 1);
            // Generated values are matched to entities by row order; one row per statement when the provider's
            // RETURNING/OUTPUT does not keep insert order.
            if (useReturning && !ctx.Capabilities.ReturningPreservesOrder) perStatement = 1;
            // Without RETURNING, generated identities come from the last-insert-id, which covers one statement at a time.

            var columnNames = shape.ColumnNames;
            var collector = new ValueCollector();
            foreach (var chunk in rows.Chunk(perStatement))
            {
                var values = new IReadOnlyList<SqlExpr>[chunk.Length];
                for (var r = 0; r < chunk.Length; r++)
                {
                    var entity = entities[chunk[r]];
                    var row = new SqlExpr[columns.Length];
                    for (var c = 0; c < columns.Length; c++) row[c] = Value(accessor, entity, columns[c], collector);
                    values[r] = row;
                }
                var statement = new InsertStatement(table, columnNames, values)
                {
                    Returning = useReturning ? shape.GeneratedNames : [],
                    ExplicitIdentity = explicitIdentity && identity is not null,
                };
                commands.Add(new WriteCommand(statement, WriteKind.Insert, names.Table, chunk.Length, DataTags.TableOnly(names.Table))
                {
                    FirstRow = chunk[0],
                    // Rows with and without explicit identities are planned in separate groups, so a chunk's rows need not be
                    // consecutive in the caller's list (generated, explicit, generated): returned values go back by index.
                    RowIndices = chunk,
                    ReturnedColumns = useReturning ? generated : [],
                    IdentityFromLastInsertId = !useReturning && !explicitIdentity ? identity : null,
                });
            }
        }

        return commands;
    }

    private static int[] AllRows(int count)
    {
        var rows = new int[count];
        for (var i = 0; i < count; i++) rows[i] = i;
        return rows;
    }

    /// <summary>The columns an INSERT writes and reads back, per entity, naming policy and identity mode (cached).</summary>
    private sealed record InsertShape(ColumnMap[] Columns, string[] ColumnNames, ColumnMap[] Generated, string[] GeneratedNames)
    {
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<(EntityMap Map, EntityNames Names, bool Explicit), InsertShape> Shapes = new();

        public static InsertShape For(EntityMap map, EntityNames names, bool explicitIdentity) =>
            Shapes.TryGetValue((map, names, explicitIdentity), out var shape) ? shape : Shapes.GetOrAdd((map, names, explicitIdentity), Build);

        private static InsertShape Build((EntityMap Map, EntityNames Names, bool Explicit) key)
        {
            var columns = key.Map.Columns.Where(c => IsWritable(c) && (key.Explicit || !c.Has(ColumnRoles.Identity))).ToArray();
            var generated = key.Map.Columns.Where(c => (!key.Explicit && c.Has(ColumnRoles.Identity)) || c.DataType == DataType.RowVersion).ToArray();
            return new InsertShape(columns, columns.Select(key.Names.Of).ToArray(), generated, generated.Select(key.Names.Of).ToArray());
        }
    }

    // ── Update ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Plans an UPDATE of <paramref name="entity"/> by key. With <paramref name="onlyProperties"/>, only those properties
    /// (plus audit columns and the concurrency token) are written.
    /// </summary>
    public static Result<WriteCommand> Update<T>(IEntityAccessor<T> accessor, T entity, WriteContext ctx,
        IReadOnlyCollection<string>? onlyProperties = null)
    {
        var map = accessor.Map;
        if (map.Key.IsEmpty) return DataErrors.NoPrimaryKey(map.ClrType.Name);
        if (Stamp(accessor, entity, ctx, ctx.Time.GetUtcNow(), insert: false) is { } error) return error;

        var names = map.GetNames(ctx.Policy);
        List<SetItem> set = new(onlyProperties is null ? map.Columns.Count : onlyProperties.Count + 2);
        var collector = new ValueCollector();
        foreach (var column in map.Columns)
        {
            if (!IsWritable(column) || column.Has(ColumnRoles.Key) || column.Has(ColumnRoles.Identity) || column.Has(ColumnRoles.CreatedAt)
                || column.Has(ColumnRoles.CreatedBy) || column.Has(ColumnRoles.TenantKey) || column.Has(ColumnRoles.ConcurrencyToken))
                continue;
            var forced = column.Has(ColumnRoles.UpdatedAt) || column.Has(ColumnRoles.UpdatedBy);
            // Without a current user the entity's UpdatedBy is whatever the caller left there: a partial update does not write it.
            if (column.Has(ColumnRoles.UpdatedBy) && ctx.User is null) forced = false;
            if (onlyProperties is not null && !forced && !onlyProperties.Contains(column.PropertyName)) continue;
            set.Add(new SetItem(names.Of(column), Value(accessor, entity, column, collector)));
        }

        var key = accessor.GetKey(entity);
        var tenantScope = TenantPredicate(map, names, ctx);
        if (tenantScope.IsFailure) return tenantScope.Error!;
        var where = And(And(KeyPredicate(map, names, key), tenantScope.Value), TypeScope(map, names))!;

        Action? onSuccess = null;
        ColumnMap[] returned = [];
        if (map.ConcurrencyToken is { } token)
        {
            var current = accessor.GetValue(entity, token.Ordinal);
            if (token.DataType == DataType.RowVersion)
            {
                // The server writes a new value itself. Without a native row version nothing would ever change the token.
                if (!ctx.Capabilities.RowVersion)
                    return DataErrors.Unsupported($"'{map.ClrType.Name}.{token.PropertyName}' is a row version, which this database does not generate. Use an int, long or plain byte[] [ConcurrencyToken].");
                where = And(where, Equal(names.Of(token), current, token));
                if (ctx.Capabilities.Returning) returned = [token];
            }
            else if (token.ValueType == typeof(byte[]))
            {
                // A binary token the database does not generate: every update writes a new random one.
                var next = NewBinaryToken();
                set.Add(new SetItem(names.Of(token), new ParameterExpr(SqlParameterValue.ForColumn(next, token))));
                where = And(where, Equal(names.Of(token), current, token));
                onSuccess = () => accessor.SetValue(entity, token.Ordinal, next);
            }
            else
            {
                var next = token.ValueType == typeof(long) ? (object)(Convert.ToInt64(current) + 1) : Convert.ToInt32(current) + 1;
                set.Add(new SetItem(names.Of(token), new ParameterExpr(SqlParameterValue.ForColumn(next, token))));
                where = And(where, Equal(names.Of(token), current, token));
                onSuccess = () => accessor.SetValue(entity, token.Ordinal, next);
            }
        }

        if (set.Count == 0) return DataErrors.Validation($"Nothing to update on '{map.ClrType.Name}'.");

        var statement = new UpdateStatement(TableOf(map, names, ctx), set)
        {
            Where = where,
            Returning = returned.Length == 0 ? [] : [names.Of(returned[0])],
        };
        return new WriteCommand(statement, WriteKind.Update, names.Table, 1, Tags(names.Table, key))
        {
            Check = RowCheck.ExactlyOne,
            MatchWhere = where,   // MatchCheck is built from it only when an update reports no changed row
            ReturnedColumns = returned,
            OnSuccess = onSuccess,
        };
    }

    // ── Delete ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Plans the delete of <paramref name="entity"/>: a soft delete (setting the <c>[SoftDelete]</c> timestamp) unless
    /// <paramref name="hard"/> or the entity has no soft-delete column. Checks the concurrency token when there is one.
    /// </summary>
    public static Result<WriteCommand> Delete<T>(IEntityAccessor<T> accessor, T entity, WriteContext ctx, bool hard = false)
    {
        var map = accessor.Map;
        if (map.Key.IsEmpty) return DataErrors.NoPrimaryKey(map.ClrType.Name);
        var names = map.GetNames(ctx.Policy);
        object? token = map.ConcurrencyToken is { } t ? accessor.GetValue(entity, t.Ordinal) : null;
        var planned = DeleteCore(map, names, accessor.GetKey(entity), ctx, hard, token, checkToken: true);
        if (planned.IsFailure) return planned;

        var command = planned.Value!;
        if (command.Kind == WriteKind.Delete && command.Statement is UpdateStatement && map.SoftDelete is { } soft)
        {
            var at = command.SoftDeletedAt!.Value;
            command = command with
            {
                OnSuccess = () =>
                {
                    accessor.SetValue(entity, soft.Ordinal, soft.ValueType == typeof(DateTime) ? (object)at.UtcDateTime : at);
                    if (token is int i) accessor.SetValue(entity, map.ConcurrencyToken!.Ordinal, i + 1);
                    if (token is long l) accessor.SetValue(entity, map.ConcurrencyToken!.Ordinal, l + 1);
                },
            };
        }
        return map.ConcurrencyToken is not null ? command with { Check = RowCheck.ExactlyOne } : command;
    }

    /// <summary>Plans a delete by key (soft unless <paramref name="hard"/>). The affected-row count says whether the row existed.</summary>
    public static Result<WriteCommand> DeleteByKey(EntityMap map, EntityKey key, WriteContext ctx, bool hard = false)
    {
        if (map.Key.IsEmpty) return DataErrors.NoPrimaryKey(map.ClrType.Name);
        if (key.Count != map.Key.Columns.Count)
            return DataErrors.Validation($"'{map.ClrType.Name}' has a key of {map.Key.Columns.Count} column(s); {key.Count} value(s) were given.");
        return DeleteCore(map, map.GetNames(ctx.Policy), key, ctx, hard, token: null);
    }

    private static Result<WriteCommand> DeleteCore(EntityMap map, EntityNames names, EntityKey key, WriteContext ctx, bool hard, object? token,
        bool checkToken = false)
    {
        var tenantScope = TenantPredicate(map, names, ctx);
        if (tenantScope.IsFailure) return tenantScope.Error!;
        var where = And(And(KeyPredicate(map, names, key), tenantScope.Value), TypeScope(map, names));
        // A null token is checked like any other value (IS NULL), as an update does: skipping it would delete an unseen version.
        if (checkToken && map.ConcurrencyToken is { } t) where = And(where, Equal(names.Of(t), token, t));
        var table = TableOf(map, names, ctx);

        if (!hard && map.SoftDelete is { } soft)
        {
            var now = ctx.Time.GetUtcNow();
            List<SetItem> set = [new SetItem(names.Of(soft), TimeValue(soft, now))];
            if (map.UpdatedAt is { } updatedAt) set.Add(new SetItem(names.Of(updatedAt), TimeValue(updatedAt, now)));
            if (map.UpdatedBy is { } updatedBy && ctx.User is not null)
                set.Add(new SetItem(names.Of(updatedBy), new ParameterExpr(SqlParameterValue.ForColumn(ctx.User, updatedBy))));
            AddVersionIncrement(map, names, set);
            where = And(where, new IsNullExpr(new ColumnExpr(names.Of(soft))));
            return new WriteCommand(new UpdateStatement(table, set) { Where = where }, WriteKind.Delete, names.Table, 1, Tags(names.Table, key))
            {
                SoftDeletedAt = now,
            };
        }

        return new WriteCommand(new DeleteStatement(table) { Where = where }, WriteKind.Delete, names.Table, 1, Tags(names.Table, key));
    }

    // ── Upsert ──────────────────────────────────────────────────────────────

    /// <summary>Plans upserts (insert, or update/ignore when the conflict key exists), split into batches.</summary>
    public static Result<IReadOnlyList<WriteCommand>> Upsert<T>(IEntityAccessor<T> accessor, IReadOnlyList<T> entities, WriteContext ctx,
        UpsertOptions? options = null)
    {
        // Rows that bring their own identity and rows that leave it to the server need different column lists. Mixed in
        // one statement, the identity column would be dropped for every row and explicit identities silently replaced.
        if (accessor.Map.Identity is { } identity && entities.Count > 1)
        {
            var explicitRows = new List<int>();
            var generatedRows = new List<int>();
            for (var i = 0; i < entities.Count; i++)
                (IsDefault(accessor.GetValue(entities[i], identity.Ordinal)) ? generatedRows : explicitRows).Add(i);
            if (explicitRows.Count > 0 && generatedRows.Count > 0)
            {
                List<WriteCommand> all = [];
                foreach (var group in new[] { explicitRows, generatedRows })
                {
                    var planned = UpsertGroup(accessor, group.Select(i => entities[i]).ToList(), ctx, options);
                    if (planned.IsFailure) return planned.Error!;
                    // Map each command's rows back to the caller's entity indices.
                    all.AddRange(planned.Value!.Select(c => c.Rows == 0 ? c : c with
                    {
                        RowIndices = Enumerable.Range(0, c.Rows).Select(r => group[c.EntityIndex(r)]).ToArray(),
                        FirstRow = group[c.EntityIndex(0)],
                    }));
                }
                return all;
            }
        }
        return UpsertGroup(accessor, entities, ctx, options);
    }

    private static Result<IReadOnlyList<WriteCommand>> UpsertGroup<T>(IEntityAccessor<T> accessor, IReadOnlyList<T> entities, WriteContext ctx,
        UpsertOptions? options)
    {
        options ??= new UpsertOptions();
        var map = accessor.Map;
        if (!map.IsTable) return DataErrors.Unsupported($"'{map.ClrType.Name}' is a [DataRow] type and cannot be written.");
        if (entities.Count == 0) return Result<IReadOnlyList<WriteCommand>>.Success([]);

        var now = ctx.Time.GetUtcNow();
        foreach (var entity in entities)
            if (Stamp(accessor, entity, ctx, now, insert: true) is { } error) return error;

        var names = map.GetNames(ctx.Policy);
        var identityGenerated = map.Identity is { } id && entities.Any(e => IsDefault(accessor.GetValue(e, id.Ordinal)));
        var columns = map.Columns.Where(c => IsWritable(c) && !(identityGenerated && c.Has(ColumnRoles.Identity))).ToArray();

        ColumnMap[] conflict;
        if (options.ConflictProperties is { Count: > 0 } props)
        {
            var resolved = props.Select(map.FindProperty).ToArray();
            if (resolved.Any(c => c is null))
                return DataErrors.Validation($"Conflict properties of '{map.ClrType.Name}' must be mapped: {string.Join(", ", props)}.");
            conflict = resolved!;
            if (ctx.Dialect.UpsertRequiresMappedConflictKey)
            {
                var selected = conflict.ToHashSet();
                var unique = selected.SetEquals(map.Key.Columns) ||
                    map.Indexes.Any(i => i.Unique && selected.SetEquals(i.Columns.Select(c => c.Column)));
                if (selected.Count != conflict.Length || !unique || conflict.Any(c => !columns.Contains(c)))
                    return DataErrors.Validation($"Conflict properties of '{map.ClrType.Name}' must match a mapped primary key or unique index and be included in the insert.");
            }
        }
        else
        {
            conflict = map.Key.Columns.ToArray();
            if (conflict.Length == 0 || conflict.Any(c => !columns.Contains(c)))
            {
                var unique = map.Indexes.FirstOrDefault(i => i.Unique && i.Columns.All(c => columns.Contains(c.Column)));
                if (unique is null)
                    return DataErrors.Validation(
                        $"Upsert on '{map.ClrType.Name}' needs a conflict key: give the key values, declare a unique index, or set ConflictProperties.");
                conflict = unique.Columns.Select(c => c.Column).ToArray();
            }
        }

        foreach (var name in options.IncrementProperties.Concat(options.UpdateProperties ?? []))
            if (map.FindProperty(name) is null)
                return DataErrors.Validation($"'{name}' is not a mapped property of '{map.ClrType.Name}'.");

        List<SetItem> updateSet = [];
        if (!options.IgnoreOnConflict)
        {
            foreach (var column in columns)
            {
                if (conflict.Contains(column) || column.Has(ColumnRoles.Key) || column.Has(ColumnRoles.CreatedAt)
                    || column.Has(ColumnRoles.CreatedBy) || column.Has(ColumnRoles.TenantKey) || column.Has(ColumnRoles.Identity))
                    continue;
                var name = names.Of(column);
                if (column.Has(ColumnRoles.ConcurrencyToken) && TokenBump(column, name) is { } bump)
                    updateSet.Add(bump);
                else if (options.IncrementProperties.Contains(column.PropertyName))
                    updateSet.Add(new SetItem(name, new BinaryExpr(SqlBinaryOperator.Add, new ColumnExpr(name), new ExcludedExpr(name))));
                else if (options.UpdateProperties is null || options.UpdateProperties.Contains(column.PropertyName)
                         || column.Has(ColumnRoles.UpdatedAt) || (column.Has(ColumnRoles.UpdatedBy) && ctx.User is not null))
                    updateSet.Add(new SetItem(name, new ExcludedExpr(name)));
            }
        }

        var table = TableOf(map, names, ctx);
        var perStatement = RowsPerStatement(columns.Length, ctx, ctx.Dialect.UpsertParameterMultiplier);
        List<WriteCommand> commands = [];
        var first = 0;
        var collector = new ValueCollector();
        // A key that appears twice goes into a later statement, so it updates the row the earlier one wrote.
        var chunks = ctx.Dialect.UpsertRejectsDuplicateKeys && entities.Count > 1
            ? ChunkByDistinctKey(accessor, entities, conflict, perStatement)
            : entities.Chunk(perStatement);
        foreach (var chunk in chunks)
        {
            var values = new IReadOnlyList<SqlExpr>[chunk.Length];
            for (var r = 0; r < chunk.Length; r++)
            {
                var row = new SqlExpr[columns.Length];
                for (var c = 0; c < columns.Length; c++) row[c] = Value(accessor, chunk[r], columns[c], collector);
                values[r] = row;
            }
            var insert = new InsertStatement(table, columns.Select(names.Of).ToArray(), values)
            {
                ExplicitIdentity = map.Identity is { } identityColumn && columns.Contains(identityColumn),
            };
            var ignore = options.IgnoreOnConflict || updateSet.Count == 0;
            // An added value (a counter, a concurrency token) must not be replayed unless nothing was committed.
            var adds = !ignore && updateSet.Exists(item => item.Value is BinaryExpr);
            var statement = new UpsertStatement(insert, conflict.Select(names.Of).ToArray())
            {
                UpdateSet = updateSet,
                IgnoreOnConflict = ignore,
                // The conflict update only touches a row of the same tenant (enforced in SQL by every dialect).
                GuardColumn = !ignore && map.TenantKey is { } guardTenant ? names.Of(guardTenant) : null,
                // Duplicates must not eat into the range of an int identity; a 64-bit one has values to spare.
                CheckBeforeInsert = identityGenerated && map.Identity!.ValueType != typeof(long) && map.Identity.ValueType != typeof(ulong),
            };
            // Fail before writing when a conflicting row belongs to another tenant or, through a derived type of a hierarchy,
            // to another type, so the caller gets an error rather than a silent no-op or an overwritten row. For tenants the
            // SQL guard above still protects against a row inserted in between.
            if (!ignore && map.TenantKey is { } tenantColumn)
                AddConflictCheck(entity => new BinaryExpr(SqlBinaryOperator.NotEqual, new ColumnExpr(names.Of(tenantColumn)),
                    new ParameterExpr(SqlParameterValue.ForColumn(accessor.GetValue(entity, tenantColumn.Ordinal), tenantColumn))), null, null);
            if (!ignore && map is { HierarchyRoot: not null, TypeFilter: { } types })
                AddConflictCheck(null, new InListExpr(new ColumnExpr(names.Of(types.Column)),
                    types.Values.Select(v => (SqlExpr)new ParameterExpr(SqlParameterValue.ForColumn(v, types.Column))).ToArray(), Negated: true),
                    $"A row in '{names.Table}' with the same key is not a {map.ClrType.Name}.");

            void AddConflictCheck(Func<T, SqlExpr>? perRow, SqlExpr? common, string? message)
            {
                List<SqlExpr> matches = new(chunk.Length);
                foreach (var entity in chunk)
                {
                    SqlExpr? match = null;
                    var complete = true;
                    foreach (var column in conflict)
                    {
                        var value = accessor.GetValue(entity, column.Ordinal);
                        complete &= value is not null;
                        match = And(match, Equal(names.Of(column), value, column));
                    }
                    if (complete) matches.Add(And(match, perRow?.Invoke(entity))!);   // a key with a null part never conflicts
                }
                if (matches.Count == 0) return;
                // Joined as a balanced tree: a chain of a thousand ORs is deeper than SQLite's expression limit.
                while (matches.Count > 1)
                {
                    List<SqlExpr> pairs = new((matches.Count + 1) / 2);
                    for (var m = 0; m < matches.Count; m += 2)
                        pairs.Add(m + 1 < matches.Count ? new BinaryExpr(SqlBinaryOperator.Or, matches[m], matches[m + 1]) : matches[m]);
                    matches = pairs;
                }
                var check = new SelectStatement(table) { Projection = [new ProjectionItem(new LiteralExpr(1))], Where = And(matches[0], common), Limit = new LiteralExpr(1) };
                commands.Add(new WriteCommand(check, WriteKind.Upsert, names.Table, 0, []) { Check = RowCheck.Empty, ConflictMessage = message });
            }
            commands.Add(new WriteCommand(statement, WriteKind.Upsert, names.Table, chunk.Length, DataTags.TableOnly(names.Table))
            {
                FirstRow = first,
                RequiresTransaction = ctx.Dialect.UpsertRequiresTransaction,
                RepeatOnDeadlock = ctx.Dialect.UpsertIsAtomic(chunk.Length, ignore) || (chunk.Length == 1 && !adds),
            });
            first += chunk.Length;
        }
        return commands;
    }

    /// <summary>
    /// Splits <paramref name="entities"/>, in order, into chunks of at most <paramref name="size"/> rows in which no conflict
    /// key appears twice. A key with a null part never conflicts.
    /// </summary>
    private static IEnumerable<T[]> ChunkByDistinctKey<T>(IEntityAccessor<T> accessor, IReadOnlyList<T> entities, ColumnMap[] conflict, int size)
    {
        List<T> chunk = [];
        HashSet<EntityKey> keys = [];
        foreach (var entity in entities)
        {
            var parts = new object[conflict.Length];
            var complete = true;
            for (var i = 0; i < parts.Length; i++)
            {
                if (accessor.GetValue(entity, conflict[i].Ordinal) is { } part) parts[i] = part;
                else complete = false;
            }
            var key = complete ? EntityKey.Of(parts) : default;
            if (chunk.Count == size || (complete && keys.Contains(key)))
            {
                yield return chunk.ToArray();
                chunk.Clear();
                keys.Clear();
            }
            chunk.Add(entity);
            if (complete) keys.Add(key);
        }
        if (chunk.Count > 0) yield return chunk.ToArray();
    }

    // ── Counters ────────────────────────────────────────────────────────────

    /// <summary>
    /// Plans an atomic <c>col = col + delta</c> on the row with <paramref name="key"/>, also writing <c>[UpdatedAt]</c>,
    /// <c>[UpdatedBy]</c> and bumping an integer concurrency token. Soft-deleted rows are left alone.
    /// </summary>
    public static Result<WriteCommand> Adjust(EntityMap map, EntityKey key, ColumnMap column, object delta, WriteContext ctx) =>
        Adjust(map, key, column, delta, ctx, subtract: false);

    /// <summary>Plans <c>col = col - delta</c> when <paramref name="subtract"/> is set (an unsigned delta cannot be negated).</summary>
    internal static Result<WriteCommand> Adjust(EntityMap map, EntityKey key, ColumnMap column, object delta, WriteContext ctx, bool subtract)
    {
        if (map.Key.IsEmpty) return DataErrors.NoPrimaryKey(map.ClrType.Name);
        if (key.Count != map.Key.Columns.Count)
            return DataErrors.Validation($"'{map.ClrType.Name}' has a key of {map.Key.Columns.Count} column(s); {key.Count} value(s) were given.");
        if (!IsNumeric(column.ValueType))
            return DataErrors.Validation($"'{map.ClrType.Name}.{column.PropertyName}' is not numeric.");
        // The same columns a set-based update refuses: a counter call must not move a row to another key or tenant,
        // or step over the concurrency check.
        const ColumnRoles guarded = ColumnRoles.Key | ColumnRoles.Identity | ColumnRoles.TenantKey | ColumnRoles.ConcurrencyToken;
        if ((column.Roles & guarded) != 0)
            return DataErrors.Validation($"'{map.ClrType.Name}.{column.PropertyName}' is a key, tenant or concurrency column and cannot be adjusted.");

        var names = map.GetNames(ctx.Policy);
        var name = names.Of(column);
        var now = ctx.Time.GetUtcNow();
        List<SetItem> set = [new SetItem(name, new BinaryExpr(subtract ? SqlBinaryOperator.Subtract : SqlBinaryOperator.Add, new ColumnExpr(name),
            new ParameterExpr(SqlParameterValue.ForColumn(delta, column))))];
        if (map.UpdatedAt is { } updatedAt && updatedAt != column) set.Add(new SetItem(names.Of(updatedAt), TimeValue(updatedAt, now)));
        if (map.UpdatedBy is { } updatedBy && ctx.User is not null)
            set.Add(new SetItem(names.Of(updatedBy), new ParameterExpr(SqlParameterValue.ForColumn(ctx.User, updatedBy))));
        if (map.ConcurrencyToken is { } token && TokenBump(token, names.Of(token)) is { } bump)
            set.Add(bump);

        var tenantScope = TenantPredicate(map, names, ctx);
        if (tenantScope.IsFailure) return tenantScope.Error!;
        var where = And(And(KeyPredicate(map, names, key), tenantScope.Value), TypeScope(map, names));
        if (map.SoftDelete is { } soft) where = And(where, new IsNullExpr(new ColumnExpr(names.Of(soft))));
        return new WriteCommand(new UpdateStatement(TableOf(map, names, ctx), set) { Where = where }, WriteKind.Update, names.Table, 1,
            Tags(names.Table, key));
    }

    private static bool IsNumeric(Type type) =>
        EntityMap.IsInteger(type) || type == typeof(decimal) || type == typeof(double) || type == typeof(float);

    // ── Helpers ─────────────────────────────────────────────────────────────

    /// <summary>The table reference of <paramref name="map"/>: declared schema, else the connection default when schemas exist.</summary>
    public static TableRef TableOf(EntityMap map, EntityNames names, WriteContext ctx) =>
        new(names.Table, ctx.Capabilities.Schemas ? map.Schema ?? ctx.DefaultSchema : null);

    /// <summary><c>key1 = @p AND key2 = @p</c> for <paramref name="key"/>.</summary>
    public static SqlExpr KeyPredicate(EntityMap map, EntityNames names, EntityKey key)
    {
        SqlExpr? where = null;
        for (var i = 0; i < map.Key.Columns.Count; i++)
        {
            var column = map.Key.Columns[i];
            where = And(where, Equal(names.Of(column), key[i], column));
        }
        return where!;
    }

    /// <summary>
    /// Keeps a write by key through a derived type of an inheritance hierarchy to that type's rows: the types share one table
    /// and one key space, so the key alone may name a row of another type. The base type covers every row.
    /// </summary>
    private static SqlExpr? TypeScope(EntityMap map, EntityNames names) =>
        map.HierarchyRoot is null ? null : CL.Data.Query.ReadPlanner.TypeCondition(map, names);

    /// <summary>
    /// The tenant condition for an update, delete or counter change of <paramref name="map"/>: null for entities without
    /// <c>[TenantKey]</c>, <c>data.tenant_missing</c> when the entity has one but no tenant is set. Writes are scoped exactly
    /// like reads, so a connection without a tenant can never change another tenant's rows.
    /// </summary>
    public static Result<SqlExpr?> TenantPredicate(EntityMap map, EntityNames names, WriteContext ctx)
    {
        if (map.TenantKey is not { } tenant) return Result<SqlExpr?>.Success(null);
        if (ctx.Tenant is null) return DataErrors.TenantMissing(map.ClrType.Name);
        return Equal(names.Of(tenant), ctx.Tenant, tenant);
    }

    private static Error? Stamp<T>(IEntityAccessor<T> accessor, T entity, WriteContext ctx, DateTimeOffset now, bool insert)
    {
        var map = accessor.Map;
        if (insert && map.CreatedAt is { } createdAt) SetTime(accessor, entity, createdAt, now);
        if (map.UpdatedAt is { } updatedAt) SetTime(accessor, entity, updatedAt, now);
        if (ctx.User is not null)
        {
            if (insert && map.CreatedBy is { } createdBy) accessor.SetValue(entity, createdBy.Ordinal, ctx.User);
            if (map.UpdatedBy is { } updatedBy) accessor.SetValue(entity, updatedBy.Ordinal, ctx.User);
        }

        if (map.TenantKey is { } tenant)
        {
            // Every write of a tenant entity needs a tenant, including inserts, upserts and bulk copy: a tenant value set on
            // the entity is not authority to write for that tenant. Write for a specific tenant through db.ForTenant(id).
            if (ctx.Tenant is null) return DataErrors.TenantMissing(map.ClrType.Name);
            var current = accessor.GetValue(entity, tenant.Ordinal);
            if (insert) accessor.SetValue(entity, tenant.Ordinal, ctx.Tenant);
            else if (!IsDefault(current) && !Equals(EntityKey.Of(current), EntityKey.Of(ctx.Tenant)))
                return DataErrors.Validation($"'{map.ClrType.Name}' belongs to another tenant.");
        }

        if (insert && map.ConcurrencyToken is { } token && IsWritable(token) && IsDefault(accessor.GetValue(entity, token.Ordinal)))
            accessor.SetValue<object>(entity, token.Ordinal, token.ValueType == typeof(byte[]) ? NewBinaryToken() : token.ValueType == typeof(long) ? 1L : 1);
        return null;
    }

    private static void SetTime<T>(IEntityAccessor<T> accessor, T entity, ColumnMap column, DateTimeOffset now) =>
        accessor.SetValue(entity, column.Ordinal, column.ValueType == typeof(DateTime) ? (object)now.UtcDateTime : now);

    private static SqlExpr TimeValue(ColumnMap column, DateTimeOffset now) =>
        new ParameterExpr(column.ValueType == typeof(DateTime) ? SqlParameterValue.For(now.UtcDateTime, column) : SqlParameterValue.For(now, column));

    internal static void AddVersionIncrement(EntityMap map, EntityNames names, List<SetItem> set)
    {
        if (map.ConcurrencyToken is { } token && set.All(s => s.Column != names.Of(token)) && TokenBump(token, names.Of(token)) is { } bump)
            set.Add(bump);
    }

    /// <summary>What a write does to the concurrency token: integers go up by one, a binary token gets a new random value, a row version is the server's.</summary>
    private static SetItem? TokenBump(ColumnMap token, string name) =>
        !IsWritable(token) ? null
        : token.ValueType == typeof(byte[]) ? new SetItem(name, new ParameterExpr(SqlParameterValue.ForColumn(NewBinaryToken(), token)))
        : new SetItem(name, new BinaryExpr(SqlBinaryOperator.Add, new ColumnExpr(name), new LiteralExpr(1)));

    private static byte[] NewBinaryToken() => System.Security.Cryptography.RandomNumberGenerator.GetBytes(8);

    private static bool IsWritable(ColumnMap column) => column.DataType != DataType.RowVersion;

    /// <summary>True when inserting <paramref name="entities"/> needs nothing read back, so the bulk path may take them.</summary>
    internal static bool CanBulkInsert<T>(IEntityAccessor<T> accessor, IReadOnlyList<T> entities)
    {
        var map = accessor.Map;
        if (map.Columns.Any(c => c.DataType == DataType.RowVersion)) return false;   // server-generated values to read back
        if (map.Identity is not { } identity) return true;
        foreach (var entity in entities)
            if (IsDefault(accessor.GetValue(entity, identity.Ordinal))) return false;   // the server assigns it: InsertMany reads it back
        return true;
    }

    /// <summary>
    /// One bulk-copy row: stamps <paramref name="entity"/> like an insert (audit, tenant, concurrency token) and returns the
    /// stored values of <paramref name="columns"/> (null = SQL NULL).
    /// </summary>
    internal static Result<SqlParameterValue?[]> BulkRow<T>(IEntityAccessor<T> accessor, T entity, ColumnMap[] columns, WriteContext ctx,
        ValueCollector collector)
    {
        if (Stamp(accessor, entity, ctx, ctx.Time.GetUtcNow(), insert: true) is { } error) return error;
        var row = new SqlParameterValue?[columns.Length];
        for (var c = 0; c < columns.Length; c++)
        {
            collector.Result = null;
            accessor.WriteColumn(entity, columns[c].Ordinal, collector);
            row[c] = collector.Result;
        }
        return row;
    }

    private static SqlExpr Value<T>(IEntityAccessor<T> accessor, T entity, ColumnMap column, ValueCollector collector)
    {
        collector.Result = null;
        accessor.WriteColumn(entity, column.Ordinal, collector);
        return collector.Result is null ? NullExpr.Instance : new ParameterExpr(collector.Result);
    }

    private static SqlExpr Equal(string column, object? value, ColumnMap map) =>
        value is null
            ? new IsNullExpr(new ColumnExpr(column))
            : new BinaryExpr(SqlBinaryOperator.Equal, new ColumnExpr(column), new ParameterExpr(SqlParameterValue.ForColumn(value, map)));

    private static SqlExpr? And(SqlExpr? left, SqlExpr? right) =>
        left is null ? right : right is null ? left : new BinaryExpr(SqlBinaryOperator.And, left, right);

    private static IReadOnlyList<string> Tags(string table, EntityKey key) => [DataTags.Table(table), DataTags.Entity(table, key)];


    /// <summary>
    /// <paramref name="command"/> without RETURNING: the statement, then a query for the generated values of its row by key
    /// (SQL Server refuses OUTPUT on a table with triggers). Only for single-row commands.
    /// </summary>
    internal static SqlStatement ReadBack<T>(WriteCommand command, IEntityAccessor<T> accessor, T entity, WriteContext ctx)
    {
        var names = accessor.Map.GetNames(ctx.Policy);
        return command.Statement switch
        {
            InsertStatement insert => insert with
            {
                // An identity is known only to the server: null lets the dialect use its last identity of this scope.
                ReadBackWhere = command.ReturnedColumns.Any(c => c.Has(ColumnRoles.Identity)) ? null : KeyPredicate(accessor.Map, names, accessor.GetKey(entity)),
                ReadBack = true,
            },
            UpdateStatement update => update with { ReadBackWhere = KeyPredicate(accessor.Map, names, accessor.GetKey(entity)) },
            _ => command.Statement,
        };
    }

    private static int RowsPerStatement(int columns, WriteContext ctx, int multiplier)
    {
        var byParameters = ctx.Capabilities.ParameterLimit / Math.Max(1, columns * Math.Max(1, multiplier));
        return Math.Max(1, Math.Min(ctx.Capabilities.MaxInsertRows, Math.Min(ctx.MaxBatchSize, byParameters)));
    }

    internal static bool IsDefault(object? value) => value switch
    {
        null => true,
        int i => i == 0,
        long l => l == 0,
        short s => s == 0,
        ushort us => us == 0,
        sbyte sb => sb == 0,
        byte b => b == 0,
        uint ui => ui == 0,
        ulong ul => ul == 0,
        Guid g => g == Guid.Empty,
        string s => s.Length == 0,
        decimal m => m == 0,
        DateTime d => d == default,
        DateTimeOffset dto => dto == default,
        // Typed ids and other converted values: default when their stored form is.
        _ when CL.Data.Mapping.Conversion.ValueConverters.TryGet(value.GetType(), out var converter) => IsDefault(converter.ToStoreObject(value)),
        _ => false,
    };

    internal sealed class ValueCollector : IColumnValueWriter
    {
        public SqlParameterValue? Result;

        public void Write<TValue>(ColumnMap column, TValue value) => Result = value is null ? null : SqlParameterValue.For(value, column);
    }
}
