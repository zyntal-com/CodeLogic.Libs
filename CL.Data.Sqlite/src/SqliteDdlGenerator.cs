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
    public override string? IntegrityCheckSql => "PRAGMA foreign_key_check";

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
    public override IReadOnlyList<string> GenerateAll(IReadOnlyList<SchemaChange> changes, TableSchema? actual)
    {
        if (actual is null || !changes.Any(c => c is AlterColumnChange or DropColumnChange or AddForeignKeyChange or DropForeignKeyChange))
            return base.GenerateAll(changes, actual);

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
        statements.AddRange(Rebuild(table));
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
        var temp = desired.Name + RebuildSuffix;
        var columns = string.Join(", ", desired.Columns.Select(c => Q(c.Name)));
        var create = CreateTable(desired with { Name = temp, Indexes = [] });
        List<string> statements = [.. create];
        statements.Add($"INSERT INTO {Q(temp)} ({columns}) SELECT {columns} FROM {Q(desired.Name)}");
        statements.Add($"DROP TABLE {Q(desired.Name)}");
        statements.Add($"ALTER TABLE {Q(temp)} RENAME TO {Q(desired.Name)}");
        statements.AddRange(desired.Indexes.Select(i => CreateIndex(desired.Name, null,
            i.Name.StartsWith("sqlite_", StringComparison.OrdinalIgnoreCase) ? i with { Name = "cl_" + i.Name } : i)));
        return statements;
    }

    private static ColumnSchema? IdentityKey(TableSchema table) =>
        table.PrimaryKey.Count == 1 && table.Column(table.PrimaryKey[0]) is { Identity: true } column ? column : null;
}
