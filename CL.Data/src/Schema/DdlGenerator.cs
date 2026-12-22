using System.Text;
using CL.Data.Sql;

namespace CL.Data.Schema;

/// <summary>
/// Writes DDL for schema changes. This base class writes standard SQL; each provider derives from it and overrides
/// what its database does differently (identity columns, renames, index options, table rebuilds).
/// </summary>
public class DdlGenerator(SqlDialect dialect)
{
    /// <summary>The dialect used for quoting.</summary>
    protected SqlDialect Dialect { get; } = dialect;

    /// <summary>The statements for <paramref name="change"/>, in order.</summary>
    public virtual IReadOnlyList<string> Generate(SchemaChange change) => change switch
    {
        CreateTableChange c => CreateTable(c.Definition),
        PrimaryKeyDrift p => throw new SqlRenderException(p.Describe()),
        AddColumnChange a => [AddColumn(a)],
        AlterColumnChange a => ChangeColumn(a),
        RenameColumnChange r => [RenameColumn(r)],
        DropColumnChange d => DropColumn(d),
        CreateIndexChange i => [CreateIndex(i.Table, i.Schema, i.Index)],
        DropIndexChange d => [DropIndex(d)],
        AddForeignKeyChange f => AddForeignKey(f),
        DropForeignKeyChange d => DropForeignKey(d),
    };

    /// <summary>
    /// The statements for one table's <paramref name="changes"/> (in plan order). Default: <see cref="Generate"/> for each
    /// change. Providers whose ALTER TABLE takes several clauses override it so a table is rebuilt once, not once per column.
    /// </summary>
    public virtual IReadOnlyList<string> GenerateAll(IReadOnlyList<SchemaChange> changes) => changes.SelectMany(Generate).ToArray();

    /// <summary>Generates a plan against the actual table, when a provider needs to preserve its existing definition.</summary>
    public virtual IReadOnlyList<string> GenerateAll(IReadOnlyList<SchemaChange> changes, TableSchema? actual) => GenerateAll(changes);

    /// <summary>Whether applying an explicit migration change requires the live catalog definition.</summary>
    public virtual bool RequiresLiveSchema(SchemaChange change) => false;

    /// <summary>True when DDL can run in a transaction (all but MySQL); a failed table plan then rolls back completely.</summary>
    public virtual bool TransactionalDdl => true;

    /// <summary>Statements run on the session before a table's changes, outside the transaction.</summary>
    public virtual IReadOnlyList<string> SessionSetup => [];

    /// <summary>Statements run on the session after a table's changes (also after a failure).</summary>
    public virtual IReadOnlyList<string> SessionTeardown => [];

    /// <summary>
    /// One statement that renames every table of <paramref name="renames"/> atomically (MySQL <c>RENAME TABLE a TO b, c TO d</c>),
    /// or null (the default). Where DDL is not transactional a restore uses it to fill staging tables first and swap them
    /// in at once, so a restore that fails while loading leaves the tables as they were.
    /// </summary>
    public virtual string? RenameTablesSql(IReadOnlyList<(string From, string To)> renames, string? schema) => null;

    /// <summary>A query that lists the tables with a foreign key to <paramref name="table"/> (one name per row), or null (the default).</summary>
    public virtual SqlText? ReferencingTablesSql(string table, string? schema) => null;

    /// <summary>Whether logical restore defers foreign-key enforcement until all tables have been loaded.</summary>
    public virtual bool DeferredRestoreForeignKeys => false;

    /// <summary>A query run before commit that must return no rows (SQLite <c>PRAGMA foreign_key_check</c>), or null.</summary>
    public virtual string? IntegrityCheckSql => null;

    /// <summary>Statements run (in the restore transaction) before rows with explicit identity values are inserted.</summary>
    public virtual IReadOnlyList<string> IdentityInsertSetup(TableSchema table) => [];

    /// <summary>Statements run after rows with explicit identity values were inserted (reset sequences).</summary>
    public virtual IReadOnlyList<string> IdentityInsertTeardown(TableSchema table) => [];

    /// <summary>
    /// Statements run after a restore's inserts when the backup recorded the table's identity high-water mark
    /// (<see cref="IdentityHighWaterSql"/>), so values of deleted rows are not handed out again. Default:
    /// <see cref="IdentityInsertTeardown(TableSchema)"/>.
    /// </summary>
    public virtual IReadOnlyList<string> IdentityInsertTeardown(TableSchema table, long? highWater) => IdentityInsertTeardown(table);

    /// <summary>
    /// A query that returns the highest identity value <paramref name="table"/> has handed out (one value; no row or NULL
    /// when there is none), for backups to record. Null (the default) when restored rows alone set the counter.
    /// </summary>
    public virtual string? IdentityHighWaterSql(TableSchema table) => null;

    /// <summary>
    /// The select-list expression a backup reads <paramref name="column"/> with; the result column must keep the column's
    /// name. Default: the quoted column. Providers cast types the driver has no plain value for to text.
    /// </summary>
    public virtual string BackupColumn(ColumnSchema column) => Q(column.Name);

    /// <summary>
    /// The expression that inserts a restored value of <paramref name="column"/>, bound as <paramref name="parameter"/>.
    /// Default: the parameter. Providers cast to the column's type where a text parameter is not accepted as it is
    /// (PostgreSQL <c>jsonb</c>, <c>xml</c>, arrays). Restore passes columns of a validated manifest only.
    /// </summary>
    public virtual string RestoreValue(ColumnSchema column, string parameter) => parameter;

    /// <summary>
    /// False when the database fills <paramref name="column"/> itself and refuses an inserted value (SQL Server
    /// <c>rowversion</c>); restore leaves such columns out of its INSERT.
    /// </summary>
    public virtual bool Insertable(ColumnSchema column) => true;

    /// <summary>A quoted, possibly schema-qualified table name.</summary>
    protected string Table(string table, string? schema) => Dialect.QuoteTable(table, schema);

    /// <summary>A quoted identifier.</summary>
    protected string Q(string identifier) => Dialect.QuoteIdentifier(identifier);

    // ── Tables ──────────────────────────────────────────────────────────────

    /// <summary>CREATE TABLE, then its indexes and foreign keys.</summary>
    protected virtual IReadOnlyList<string> CreateTable(TableSchema table)
    {
        var sb = new StringBuilder(CreateTableKeyword(table)).Append(Table(table.Name, table.Schema)).Append(" (");
        var parts = table.Columns.Select(c => ColumnDefinition(c, table)).ToList();
        if (table.PrimaryKey.Count > 0 && !InlinePrimaryKey(table))
            parts.Add("PRIMARY KEY (" + string.Join(", ", table.PrimaryKey.Select(Q)) + ")");
        parts.AddRange(InlineForeignKeys(table));
        sb.Append(string.Join(", ", parts)).Append(')').Append(TableSuffix(table));

        List<string> statements = [sb.ToString()];
        statements.AddRange(table.Indexes.Select(i => CreateIndex(table.Name, table.Schema, i)));
        statements.AddRange(PostCreateTable(table));
        return statements;
    }

    /// <summary>True when the primary key is declared on the column itself (SQLite identities).</summary>
    protected virtual bool InlinePrimaryKey(TableSchema table) => false;

    /// <summary>Foreign keys declared inside CREATE TABLE (SQLite); others add them afterwards.</summary>
    protected virtual IEnumerable<string> InlineForeignKeys(TableSchema table) => [];

    /// <summary>Statements after CREATE TABLE and its indexes. Default: one ALTER TABLE ADD CONSTRAINT per foreign key.</summary>
    protected virtual IEnumerable<string> PostCreateTable(TableSchema table) =>
        table.ForeignKeys.Select(f => AddForeignKeySql(table.Name, table.Schema, f));

    /// <summary>The words before the table name: <c>CREATE TABLE </c> (PostgreSQL: <c>CREATE UNLOGGED TABLE </c>), with the trailing space.</summary>
    protected virtual string CreateTableKeyword(TableSchema table) => "CREATE TABLE ";

    /// <summary>Text after the closing parenthesis of CREATE TABLE (MySQL engine and charset). Default: nothing.</summary>
    protected virtual string TableSuffix(TableSchema table) => "";

    /// <summary>A column definition: name, type, identity, nullability, default, collation.</summary>
    protected virtual string ColumnDefinition(ColumnSchema column, TableSchema? table)
    {
        var sb = new StringBuilder(Q(column.Name)).Append(' ').Append(ColumnType(column));
        if (column.Identity) sb.Append(IdentityClause(column));
        if (column.Collation is { } collation) sb.Append(" COLLATE ").Append(CollationName(collation));
        sb.Append(column.Nullable ? " NULL" : " NOT NULL");
        if (column.DefaultSql is { } defaultSql) sb.Append(" DEFAULT ").Append(defaultSql);
        return sb.ToString();
    }

    /// <summary>The collation as written after <c>COLLATE</c>. Default: as declared.</summary>
    protected virtual string CollationName(string collation) => collation;

    /// <summary>The column's type in DDL. Default: the store type.</summary>
    protected virtual string ColumnType(ColumnSchema column) => column.StoreType;

    /// <summary>The identity clause after the type. Default: <c>GENERATED BY DEFAULT AS IDENTITY</c>.</summary>
    protected virtual string IdentityClause(ColumnSchema column) => " GENERATED BY DEFAULT AS IDENTITY";

    // ── Columns ─────────────────────────────────────────────────────────────

    /// <summary>ALTER TABLE ADD COLUMN. A NOT NULL column without a default gets one, so existing rows stay valid.</summary>
    protected virtual string AddColumn(AddColumnChange change) =>
        $"ALTER TABLE {Table(change.Table, change.Schema)} {AddColumnKeyword} {ColumnDefinition(ColumnToAdd(change.Column), null)}";

    /// <summary><paramref name="column"/> as added to a table that may have rows: NOT NULL without a default gets an implicit one.</summary>
    protected ColumnSchema ColumnToAdd(ColumnSchema column) =>
        !column.Nullable && column.DefaultSql is null && !column.Identity && Insertable(column) ? column with { DefaultSql = DefaultOf(column) } : column;

    /// <summary><c>ADD COLUMN</c> (<c>ADD</c> on SQL Server).</summary>
    protected virtual string AddColumnKeyword => "ADD COLUMN";

    private string DefaultOf(ColumnSchema column) => column.EmptyValue switch
    {
        string text => TextDefault(column, "'" + text.Replace("'", "''", StringComparison.Ordinal) + "'"),
        byte[] bytes => BinaryLiteral(Convert.ToHexString(bytes)),
        _ => ImplicitDefault(column),
    };

    /// <summary>A quoted text as the default of <paramref name="column"/>. Default: the text itself.</summary>
    protected virtual string TextDefault(ColumnSchema column, string literal) => literal;

    /// <summary>Bytes as a literal, from their hexadecimal digits. Default: <c>X'00FF'</c>.</summary>
    protected virtual string BinaryLiteral(string hex) => "X'" + hex + "'";

    /// <summary>A default literal for adding a NOT NULL column to a table that has rows.</summary>
    protected virtual string ImplicitDefault(ColumnSchema column)
    {
        var type = column.StoreType;
        if (column.Json) return "'{}'";   // an empty text is not a JSON document
        if (type.StartsWith("bool", StringComparison.Ordinal)) return "FALSE";
        if (type is "bit" || type.StartsWith("tinyint(1)", StringComparison.Ordinal)) return "0";
        if (type.Contains("int", StringComparison.Ordinal) || type.StartsWith("decimal", StringComparison.Ordinal)
            || type.StartsWith("numeric", StringComparison.Ordinal) || type is "real" or "float" or "double" or "double precision")
            return "0";
        if (type.Contains("uuid", StringComparison.Ordinal) || type.Contains("uniqueidentifier", StringComparison.Ordinal))
            return "'00000000-0000-0000-0000-000000000000'";
        if (type.StartsWith("date", StringComparison.Ordinal) && !type.StartsWith("datetime", StringComparison.Ordinal)) return "'1970-01-01'";
        if (type.Contains("time", StringComparison.Ordinal)) return "'1970-01-01 00:00:00'";
        if (type.Contains("binary", StringComparison.Ordinal) || type.Contains("blob", StringComparison.Ordinal) || type == "bytea") return "''";
        return "''";
    }

    /// <summary>
    /// Changes a column: NULLs are replaced first when it becomes NOT NULL. With a new type as well, the replacement is a
    /// value of the new type (an empty text does not fit the number the column was), so the type changes before it.
    /// </summary>
    private IReadOnlyList<string> ChangeColumn(AlterColumnChange change)
    {
        var backfill = BackfillNulls(change);
        if (backfill.Count == 0 || !BackfillsAfterTypeChange(change)) return [.. backfill, .. AlterColumn(change)];
        var retyped = change.To with { Nullable = true };
        var current = change.From with
        {
            StoreType = change.To.StoreType, Nullable = true, Collation = change.To.Collation ?? change.From.Collation,
            Sparse = change.To.Sparse ?? change.From.Sparse, Json = change.To.Json,
        };
        return [.. AlterColumn(change with { To = retyped }), .. backfill, .. AlterColumn(change with { From = current })];
    }

    /// <summary>Whether NULLs can only be replaced once the column has its new type. Default: when the type changes.</summary>
    protected virtual bool BackfillsAfterTypeChange(AlterColumnChange change) =>
        !string.Equals(change.From.StoreType, change.To.StoreType, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Before a nullable column becomes NOT NULL: an UPDATE that replaces existing NULLs with the column's default (or an
    /// implicit one), since every database refuses the change while NULLs remain (MySQL strict mode included).
    /// </summary>
    protected virtual IReadOnlyList<string> BackfillNulls(AlterColumnChange change)
    {
        if (!change.From.Nullable || change.To.Nullable || change.To.Identity) return [];
        var value = change.To.DefaultSql ?? DefaultOf(change.To);
        return [$"UPDATE {Table(change.Table, change.Schema)} SET {Q(change.To.Name)} = {value} WHERE {Q(change.To.Name)} IS NULL"];
    }

    /// <summary>Changes a column's type and nullability.</summary>
    protected virtual IReadOnlyList<string> AlterColumn(AlterColumnChange change)
    {
        var table = Table(change.Table, change.Schema);
        List<string> statements = [];
        if (!string.Equals(change.From.StoreType, change.To.StoreType, StringComparison.OrdinalIgnoreCase))
            statements.Add($"ALTER TABLE {table} ALTER COLUMN {Q(change.To.Name)} TYPE {ColumnType(change.To)}");
        if (change.From.Nullable != change.To.Nullable)
            statements.Add($"ALTER TABLE {table} ALTER COLUMN {Q(change.To.Name)} {(change.To.Nullable ? "DROP NOT NULL" : "SET NOT NULL")}");
        return statements;
    }

    /// <summary>ALTER TABLE RENAME COLUMN.</summary>
    protected virtual string RenameColumn(RenameColumnChange change) =>
        $"ALTER TABLE {Table(change.Table, change.Schema)} RENAME COLUMN {Q(change.From)} TO {Q(change.To)}";

    /// <summary>ALTER TABLE DROP COLUMN.</summary>
    protected virtual IReadOnlyList<string> DropColumn(DropColumnChange change) =>
        [$"ALTER TABLE {Table(change.Table, change.Schema)} DROP COLUMN {Q(change.Column)}"];

    // ── Indexes ─────────────────────────────────────────────────────────────

    /// <summary>CREATE [UNIQUE] INDEX, with covering columns where supported.</summary>
    protected virtual string CreateIndex(string table, string? schema, IndexSchema index)
    {
        if (index.FullText)
            throw new SqlRenderException($"Index '{index.Name}': this database's full-text indexes are not created by table sync; create it with SQL and leave FullText off.");
        var sb = new StringBuilder("CREATE ").Append(index.Unique ? "UNIQUE " : "").Append("INDEX ").Append(IfNotExists).Append(Q(index.Name))
            .Append(" ON ").Append(Table(table, schema)).Append(" (").Append(IndexKey(index)).Append(')');
        if (SupportsInclude && index.Include.Count > 0)
            sb.Append(" INCLUDE (").Append(string.Join(", ", index.Include.Select(Q))).Append(')');
        if (index.Filter is not null) sb.Append(" WHERE (").Append(index.Filter).Append(')');
        return sb.ToString();
    }

    /// <summary>
    /// The key column list of an index (with DESC flags). Without INCLUDE support the covering columns are appended to the
    /// key for non-unique indexes only; unique indexes retain their declared key.
    /// </summary>
    protected string IndexKey(IndexSchema index)
    {
        var columns = index.Columns.Select((c, i) => Q(c) + (index.Descending.Count > i && index.Descending[i] ? " DESC" : "")).ToList();
        if (!SupportsInclude && !index.Unique)
            columns.AddRange(index.Include.Where(c => !index.Columns.Contains(c, StringComparer.OrdinalIgnoreCase)).Select(Q));
        return string.Join(", ", columns);
    }

    /// <summary><c>IF NOT EXISTS </c> where CREATE INDEX supports it and a table rebuild may already have created the index.</summary>
    protected virtual string IfNotExists => "";

    /// <summary>True when indexes support <c>INCLUDE</c>.</summary>
    protected virtual bool SupportsInclude => true;

    /// <summary>DROP INDEX.</summary>
    protected virtual string DropIndex(DropIndexChange change) =>
        change.Schema is null ? $"DROP INDEX {Q(change.Name)}" : $"DROP INDEX {Q(change.Schema)}.{Q(change.Name)}";

    // ── Foreign keys ────────────────────────────────────────────────────────

    /// <summary>ALTER TABLE ADD CONSTRAINT ... FOREIGN KEY.</summary>
    protected virtual IReadOnlyList<string> AddForeignKey(AddForeignKeyChange change) =>
        [AddForeignKeySql(change.Table, change.Schema, change.ForeignKey)];

    /// <summary>The ADD CONSTRAINT statement for <paramref name="fk"/>.</summary>
    protected string AddForeignKeySql(string table, string? schema, ForeignKeySchema fk) =>
        $"ALTER TABLE {Table(table, schema)} ADD {ForeignKeyClause(fk)}";

    /// <summary><c>CONSTRAINT name FOREIGN KEY (...) REFERENCES t (...) ON DELETE ... ON UPDATE ...</c>.</summary>
    protected virtual string ForeignKeyClause(ForeignKeySchema fk) =>
        $"CONSTRAINT {Q(fk.Name)} FOREIGN KEY ({string.Join(", ", fk.Columns.Select(Q))}) " +
        $"REFERENCES {Table(fk.ReferencedTable, fk.ReferencedSchema)} ({string.Join(", ", fk.ReferencedColumns.Select(Q))}) " +
        $"ON DELETE {Action(fk.OnDelete)} ON UPDATE {Action(fk.OnUpdate)}";

    /// <summary>A referential action in SQL.</summary>
    protected virtual string Action(ForeignKeyAction action) => action switch
    {
        ForeignKeyAction.Cascade => "CASCADE",
        ForeignKeyAction.SetNull => "SET NULL",
        ForeignKeyAction.SetDefault => "SET DEFAULT",
        ForeignKeyAction.NoAction => "NO ACTION",
        _ => "RESTRICT",
    };

    /// <summary>ALTER TABLE DROP CONSTRAINT.</summary>
    protected virtual IReadOnlyList<string> DropForeignKey(DropForeignKeyChange change) =>
        [$"ALTER TABLE {Table(change.Table, change.Schema)} DROP CONSTRAINT {Q(change.Name)}"];
}
