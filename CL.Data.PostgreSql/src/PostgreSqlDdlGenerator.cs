using CL.Data.Schema;
using CL.Data.Sql;

namespace CL.Data.PostgreSql;

/// <summary>
/// PostgreSQL DDL: identity columns, <c>ALTER COLUMN ... TYPE ... USING</c>, native <c>INCLUDE</c>, and the
/// <c>[PostgresTable]</c> options (<c>UNLOGGED</c>, <c>fillfactor</c>, <c>TABLESPACE</c>) when a table is created.
/// </summary>
public sealed partial class PostgreSqlDdlGenerator(SqlDialect dialect) : DdlGenerator(dialect)
{
    /// <inheritdoc />
    protected override string CreateTableKeyword(TableSchema table) =>
        table.Options.ContainsKey(PostgreSqlTableOptions.Unlogged) ? "CREATE UNLOGGED TABLE " : "CREATE TABLE ";

    /// <inheritdoc />
    protected override string TableSuffix(TableSchema table)
    {
        var suffix = "";
        if (table.Options.TryGetValue(PostgreSqlTableOptions.FillFactor, out var fill) && int.TryParse(fill, System.Globalization.CultureInfo.InvariantCulture, out var factor))
            suffix += string.Create(System.Globalization.CultureInfo.InvariantCulture, $" WITH (fillfactor = {Math.Clamp(factor, 10, 100)})");
        if (table.Options.TryGetValue(PostgreSqlTableOptions.Tablespace, out var tablespace) && tablespace.Length > 0)
            suffix += " TABLESPACE " + Q(tablespace);
        return suffix;
    }

    /// <inheritdoc />
    public override IReadOnlyList<string> IdentityInsertTeardown(TableSchema table)
    {
        // Explicit identity values do not advance the sequence; move it past the highest restored value.
        var quoted = Table(table.Name, table.Schema);
        var literal = "'" + quoted.Replace("'", "''", StringComparison.Ordinal) + "'";
        return table.Columns.Where(c => c.Identity).Select(c =>
            $"SELECT setval(pg_get_serial_sequence({literal}, '{c.Name.Replace("'", "''", StringComparison.Ordinal)}'), " +
            // A sequence starts at 1: values below it were given explicitly and leave it where it is (setval refuses them).
            $"GREATEST(COALESCE(MAX({Q(c.Name)}), 1), 1), COALESCE(MAX({Q(c.Name)}), 0) >= 1) FROM {quoted}").ToArray();
    }

    // Types the driver reads and binds as plain values. Every other type (jsonb, xml, arrays, ranges, inet, enums, ...)
    // travels through a backup as PostgreSQL's own text form, which the type's input function reads back.
    private static readonly HashSet<string> PlainTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "boolean", "smallint", "integer", "bigint", "numeric", "real", "double precision", "text", "varchar", "char",
        "bytea", "uuid", "date", "time", "timestamp", "timestamptz",
    };

    private static bool IsPlain(string storeType)
    {
        var open = storeType.IndexOf('(');
        return !storeType.EndsWith("[]", StringComparison.Ordinal) && PlainTypes.Contains((open < 0 ? storeType : storeType[..open]).Trim());
    }

    /// <summary>Columns of other than the plain scalar types are read as text.</summary>
    public override string BackupColumn(ColumnSchema column) =>
        IsPlain(column.StoreType) ? base.BackupColumn(column) : $"CAST({Q(column.Name)} AS text) AS {Q(column.Name)}";

    /// <summary>
    /// Values of other than the plain scalar types are cast to the column's type: PostgreSQL does not assign a text
    /// parameter to <c>jsonb</c>, <c>xml</c> or an array by itself.
    /// </summary>
    /// <remarks>
    /// A <c>timestamp</c> without time zone is bound as <c>timestamptz</c>, which the server would convert with the session's
    /// time zone: it is converted as UTC, which gives back the wall clock the backup read.
    /// </remarks>
    public override string RestoreValue(ColumnSchema column, string parameter) =>
        !IsPlain(column.StoreType) ? $"CAST({parameter} AS {column.StoreType})"
        : column.StoreType.Equals("timestamp", StringComparison.OrdinalIgnoreCase) || column.StoreType.StartsWith("timestamp(", StringComparison.OrdinalIgnoreCase)
            ? $"(CAST({parameter} AS timestamptz) AT TIME ZONE 'UTC')"
        : parameter;

    /// <inheritdoc />
    protected override string BinaryLiteral(string hex) => $"'\\x{hex}'";

    /// <inheritdoc />
    protected override string ImplicitDefault(ColumnSchema column)
    {
        var type = column.StoreType;
        if (type.EndsWith("[]", StringComparison.Ordinal) || type is "json" or "jsonb") return "'{}'";
        if (type.StartsWith("interval", StringComparison.Ordinal)) return "'0'";
        if (type.EndsWith("range", StringComparison.Ordinal)) return type.EndsWith("multirange", StringComparison.Ordinal) ? "'{}'" : "'empty'";
        return base.ImplicitDefault(column);
    }

    /// <summary>
    /// A collation declared without quotes is quoted when PostgreSQL would read it as something else: <c>en_US.utf8</c>
    /// (schema <c>en_us</c>) or <c>C</c> (folded to <c>c</c>). Quoted, lower-case and schema-qualified lower-case names stay
    /// as declared.
    /// </summary>
    protected override string CollationName(string collation) =>
        collation.Contains('"', StringComparison.Ordinal) || PlainName().IsMatch(collation) ? collation : Q(collation);

    [System.Text.RegularExpressions.GeneratedRegex(@"^[a-z_][a-z0-9_$]*(\.[a-z_][a-z0-9_$]*)?$")]
    private static partial System.Text.RegularExpressions.Regex PlainName();

    /// <inheritdoc />
    protected override IReadOnlyList<string> AlterColumn(AlterColumnChange change)
    {
        var table = Table(change.Table, change.Schema);
        var column = Q(change.To.Name);
        List<string> statements = [];
        if (!string.Equals(change.From.StoreType, change.To.StoreType, StringComparison.OrdinalIgnoreCase))
            statements.Add($"ALTER TABLE {table} ALTER COLUMN {column} TYPE {change.To.StoreType} USING {column}::{change.To.StoreType}");
        if (change.From.Nullable != change.To.Nullable)
            statements.Add($"ALTER TABLE {table} ALTER COLUMN {column} {(change.To.Nullable ? "DROP NOT NULL" : "SET NOT NULL")}");
        return statements;
    }
}

/// <summary>Table options of PostgreSQL tables, from <c>[PostgresTable]</c>.</summary>
internal static class PostgreSqlTableOptions
{
    public const string Unlogged = "unlogged";
    public const string FillFactor = "fillfactor";
    public const string Tablespace = "tablespace";

    public static IReadOnlyDictionary<string, string> For(CL.Data.Mapping.EntityMap map)
    {
        var result = new Dictionary<string, string>();
        if (map.Hint<PostgresTableAttribute>() is not { } hint) return result;
        if (hint.Unlogged) result[Unlogged] = "true";
        if (hint.FillFactor > 0) result[FillFactor] = hint.FillFactor.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (!string.IsNullOrWhiteSpace(hint.Tablespace)) result[Tablespace] = hint.Tablespace;
        return result;
    }
}
