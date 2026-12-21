using System.Text;
using CL.Data.Schema;
using CL.Data.Sql;

namespace CL.Data.Sqlite;

/// <summary>
/// SQLite DDL. Identity keys are <c>INTEGER PRIMARY KEY AUTOINCREMENT</c> and foreign keys are declared inside
/// CREATE TABLE. SQLite cannot alter a column's type or add/drop constraints, so those changes rebuild the table:
/// create the new shape, copy the rows, drop the old table, rename, recreate indexes.
/// </summary>
public sealed class SqliteDdlGenerator(SqlDialect dialect) : DdlGenerator(dialect)
{
    private const string RebuildSuffix = "__cl_rebuild";

    // A rebuild drops the old table; with foreign keys on, that would cascade into child tables. Keys are checked
    // before commit instead.

    /// <inheritdoc />
    public override IReadOnlyList<string> SessionSetup => ["PRAGMA foreign_keys = OFF"];

    /// <inheritdoc />
    public override IReadOnlyList<string> SessionTeardown => ["PRAGMA foreign_keys = ON"];

    /// <inheritdoc />
    public override bool DeferredRestoreForeignKeys => true;

    /// <inheritdoc />
    public override string? IntegrityCheckSql => "PRAGMA foreign_key_check";

    /// <summary>The table's <c>sqlite_sequence</c> entry: the highest <c>AUTOINCREMENT</c> value it has handed out.</summary>
    public override string? IdentityHighWaterSql(TableSchema table) =>
        IdentityKey(table) is null ? null : $"SELECT seq FROM sqlite_sequence WHERE name = {Literal(table.Name)}";

    /// <summary>Raises the table's <c>sqlite_sequence</c> entry to the backed-up mark; the inserted rows set it to their highest value only.</summary>
    public override IReadOnlyList<string> IdentityInsertTeardown(TableSchema table, long? highWater)
    {
        if (highWater is not { } mark || IdentityKey(table) is null) return IdentityInsertTeardown(table);
        var name = Literal(table.Name);
        var value = mark.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return
        [
            .. IdentityInsertTeardown(table),
            $"UPDATE sqlite_sequence SET seq = {value} WHERE name = {name} AND seq < {value}",
            $"INSERT INTO sqlite_sequence (name, seq) SELECT {name}, {value} WHERE NOT EXISTS (SELECT 1 FROM sqlite_sequence WHERE name = {name})",
        ];
    }

    private static string Literal(string value) => "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";

    /// <summary>
    /// A Guid is a 16-byte BLOB: the general default (an empty text) cannot be read back as one, so existing rows get the
    /// empty Guid. The same goes for dates, times and durations, which are text in a fixed format.
    /// </summary>
    protected override string ImplicitDefault(ColumnSchema column) =>
        column.IsGuid ? "X'00000000000000000000000000000000'"
        : !column.StoreType.Equals("text", StringComparison.OrdinalIgnoreCase) ? base.ImplicitDefault(column)
        : column.TimeType switch
        {
            DataType.Date => "'1970-01-01'",
            DataType.Time or DataType.Interval => "'00:00:00'",
            DataType.DateTime => "'1970-01-01 00:00:00'",
            DataType.DateTimeOffset => "'1970-01-01 00:00:00+00:00'",
            _ => base.ImplicitDefault(column),
        };

    /// <summary>A rebuild copies any value into the column's new type.</summary>
    protected override bool BackfillsAfterTypeChange(AlterColumnChange change) => false;

    /// <inheritdoc />
    protected override bool SupportsInclude => false;

    /// <inheritdoc />
    protected override string IfNotExists => "IF NOT EXISTS ";   // a rebuild earlier in the plan may have created it

    /// <inheritdoc />
    protected override bool InlinePrimaryKey(TableSchema table) => IdentityKey(table) is not null;

    /// <inheritdoc />
    protected override string ColumnDefinition(ColumnSchema column, TableSchema? table)
    {
        if (column.Identity && table is not null && IdentityKey(table) == column)
            return $"{Q(column.Name)} INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL";
        return base.ColumnDefinition(column with { Identity = false }, table);
    }

    /// <inheritdoc />
    protected override IEnumerable<string> InlineForeignKeys(TableSchema table) => table.ForeignKeys.Select(ForeignKeyClause);

    /// <inheritdoc />
    protected override IEnumerable<string> PostCreateTable(TableSchema table) => [];

    /// <inheritdoc />
    protected override string TableSuffix(TableSchema table)
    {
        var suffix = new StringBuilder();
        if (table.Options.ContainsKey("without_rowid")) suffix.Append(" WITHOUT ROWID");
        if (table.Options.ContainsKey("strict")) suffix.Append(suffix.Length > 0 ? ", STRICT" : " STRICT");
        return suffix.ToString();
    }

    /// <inheritdoc />
    protected override IReadOnlyList<string> AlterColumn(AlterColumnChange change) => Rebuild(change.Desired);

    /// <inheritdoc />
    protected override IReadOnlyList<string> DropColumn(DropColumnChange change) => Rebuild(change.Desired);

    /// <inheritdoc />
    protected override IReadOnlyList<string> AddForeignKey(AddForeignKeyChange change) => Rebuild(change.Desired);

    /// <inheritdoc />
    protected override IReadOnlyList<string> DropForeignKey(DropForeignKeyChange change) => Rebuild(change.Desired);

    /// <inheritdoc />
    public override bool RequiresLiveSchema(SchemaChange change) => change is not CreateTableChange;

    /// <inheritdoc />
    public override IReadOnlyList<string> GenerateAll(IReadOnlyList<SchemaChange> changes, TableSchema? actual)
    {
        var native = actual is null ? null : SqliteNativeSchema.For(actual);
        if (native is null && changes.Any(c => c is AlterColumnChange or DropColumnChange or AddForeignKeyChange or DropForeignKeyChange))
            throw new SqlRenderException("SQLite rebuild requires live catalog metadata; read the table before generating the plan.");
        if (native is { VirtualTable: true } && changes.Count > 0)
            throw new SqlRenderException("SQLite virtual tables must be managed through explicit migrations.");
        if (native is not null && changes.Any(c => c is CreateIndexChange create && native.Indexes.ContainsKey(create.Index.Name)))
            throw new SqlRenderException("A modeled index conflicts with a SQLite native index. Apply an explicit migration to change the native index first.");
        if (native is not null && changes.Any(c => c is AddColumnChange add && native.Generated.ContainsKey(add.Column.Name)))
            throw new SqlRenderException("A modeled column conflicts with a SQLite generated column. Leave the generated column outside the model.");
        if (actual is null || !changes.Any(c => c is AlterColumnChange or DropColumnChange or AddForeignKeyChange or DropForeignKeyChange))
            return base.GenerateAll(changes, actual);

        // Native dependencies cannot be rewritten by a portable model. Refuse destructive changes when they
        // would affect such dependencies; the caller can use a native rename or migration first.
        if (native is not null && changes.Any(change => change switch
        {
            RenameColumnChange rename => native.Mentions(rename.From),
            DropColumnChange drop => native.Mentions(drop.Column),
            AddColumnChange add => native.Generated.ContainsKey(add.Column.Name),
            _ => false,
        }))
            throw new SqlRenderException("A SQLite rebuild would change a column referenced by a native schema object. Apply an explicit migration for that dependency first.");

        var table = actual;
        List<string> statements = [];
        foreach (var change in changes)
        {
            switch (change)
            {
                case AddColumnChange add:
                    table = table with { Columns = [.. table.Columns, ColumnToAdd(add.Column)] };
                    statements.AddRange(Generate(add));
                    break;
                case RenameColumnChange rename:
                    table = Rename(table, rename);
                    if (native is not null)
                        native = native.Rename(rename.From, rename.To);
                    statements.AddRange(Generate(rename));
                    break;
                case AlterColumnChange alter:
                    statements.AddRange(BackfillNulls(alter));
                    table = table with
                    {
                        Columns = table.Columns.Select(c => Same(c.Name, alter.To.Name)
                            ? c with { StoreType = alter.To.StoreType, Nullable = alter.To.Nullable }
                            : c).ToArray(),
                    };
                    break;
                case DropColumnChange drop:
                    table = table with { Columns = table.Columns.Where(c => !Same(c.Name, drop.Column)).ToArray() };
                    break;
                case CreateIndexChange create:
                    table = table with { Indexes = [.. table.Indexes, create.Index] };
                    break;
                case DropIndexChange drop:
                    table = table with { Indexes = table.Indexes.Where(i => !Same(i.Name, drop.Name)).ToArray() };
                    break;
                case AddForeignKeyChange add:
                    table = table with { ForeignKeys = [.. table.ForeignKeys, add.ForeignKey] };
                    break;
                case DropForeignKeyChange drop:
                    table = table with { ForeignKeys = table.ForeignKeys.Where(f => !Same(f.Name, drop.Name)).ToArray() };
                    break;
                case CreateTableChange create:
                    statements.AddRange(Generate(create));
                    break;
            }
        }
        statements.AddRange(Rebuild(table, native));
        return statements;
    }

    private static TableSchema Rename(TableSchema table, RenameColumnChange change)
    {
        string Column(string name) => Same(name, change.From) ? change.To : name;
        string[] Columns(IReadOnlyList<string> names) => names.Select(Column).ToArray();
        return table with
        {
            Columns = table.Columns.Select(c => Same(c.Name, change.From) ? c with { Name = change.To } : c).ToArray(),
            PrimaryKey = Columns(table.PrimaryKey),
            Indexes = table.Indexes.Select(i => i with { Columns = Columns(i.Columns) }).ToArray(),
            ForeignKeys = table.ForeignKeys.Select(f => f with
            {
                Columns = Columns(f.Columns),
                ReferencedColumns = Same(f.ReferencedTable, table.Name) ? Columns(f.ReferencedColumns) : f.ReferencedColumns,
            }).ToArray(),
        };
    }

    private static bool Same(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    /// <summary>The statements that rebuild a table into <paramref name="desired"/>, keeping its rows.</summary>
    public IReadOnlyList<string> Rebuild(TableSchema desired)
    {
        var native = SqliteNativeSchema.For(desired) ?? throw new SqlRenderException("SQLite rebuild requires live catalog metadata; read the table before generating the plan.");
        if (native.ColumnOrder.Any(name => !native.Generated.ContainsKey(name) && desired.Column(name) is null && native.Mentions(name)))
            throw new SqlRenderException("A SQLite rebuild would remove a column referenced by a native schema object. Apply an explicit migration for that dependency first.");
        return Rebuild(desired, native);
    }

    private IReadOnlyList<string> Rebuild(TableSchema desired, SqliteNativeSchema? native)
    {
        if (native is { VirtualTable: true }) throw new SqlRenderException("SQLite virtual tables must be managed through explicit migrations.");
        var temp = desired.Name + RebuildSuffix;
        var columns = string.Join(", ", desired.Columns.Select(c => Q(c.Name)));
        var table = desired with { Name = temp, Indexes = [] };
        string Define(ColumnSchema c) => ColumnDefinition(c, table) +
            (native?.ColumnClauses.TryGetValue(c.Name, out var checks) == true ? " " + string.Join(" ", checks) : "");
        List<string> parts = [];
        HashSet<string> emitted = new(StringComparer.OrdinalIgnoreCase);
        if (native is not null)
        {
            foreach (var name in native.ColumnOrder)
            {
                if (native.Generated.TryGetValue(name, out var generated)) parts.Add(generated);
                else if (desired.Column(name) is { } column) { parts.Add(Define(column)); emitted.Add(column.Name); }
            }
        }
        parts.AddRange(desired.Columns.Where(c => !emitted.Contains(c.Name)).Select(Define));
        if (table.PrimaryKey.Count > 0 && !InlinePrimaryKey(table))
            parts.Add("PRIMARY KEY (" + string.Join(", ", table.PrimaryKey.Select(Q)) + ")");
        if (native is not null) parts.AddRange(native.TableConstraints);
        parts.AddRange(InlineForeignKeys(table));
        var definitions = native is null ? string.Join(", ", parts) : "\n" + string.Join("\n, ", parts) + "\n";
        List<string> statements = [$"CREATE TABLE {Q(temp)} ({definitions}){TableSuffix(table)}"];
        statements.Add($"INSERT INTO {Q(temp)} ({columns}) SELECT {columns} FROM {Q(desired.Name)}");
        if (IdentityKey(table) is not null)
        {
            // The copy leaves the new table's AUTOINCREMENT mark at its highest row; the old table's mark (which also
            // covers deleted rows) goes with the dropped table. Carry it over, so no value is handed out twice.
            var mark = $"(SELECT seq FROM sqlite_sequence WHERE name = {Literal(desired.Name)})";
            statements.Add($"UPDATE sqlite_sequence SET seq = {mark} WHERE name = {Literal(temp)} AND seq < {mark}");
            statements.Add($"INSERT INTO sqlite_sequence (name, seq) SELECT {Literal(temp)}, seq FROM sqlite_sequence WHERE name = {Literal(desired.Name)} " +
                           $"AND NOT EXISTS (SELECT 1 FROM sqlite_sequence WHERE name = {Literal(temp)})");
        }
        statements.Add($"DROP TABLE {Q(desired.Name)}");
        statements.Add($"ALTER TABLE {Q(temp)} RENAME TO {Q(desired.Name)}");
        // A partial index of the model that the table already has is recreated from its own definition below.
        statements.AddRange(desired.Indexes.Where(i => native is null || !native.Indexes.ContainsKey(i.Name)).Select(i => CreateIndex(desired.Name, null,
            i.Name.StartsWith("sqlite_", StringComparison.OrdinalIgnoreCase) ? i with { Name = "cl_" + i.Name } : i)));
        if (native is not null)
        {
            statements.AddRange(native.Indexes.Values);
            statements.AddRange(native.Triggers);
        }
        return statements;
    }

    private static ColumnSchema? IdentityKey(TableSchema table) =>
        table.PrimaryKey.Count == 1 && table.Column(table.PrimaryKey[0]) is { Identity: true } column ? column : null;
}
