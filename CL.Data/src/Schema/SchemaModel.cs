namespace CL.Data.Schema;

/// <summary>A column as the database sees it.</summary>
/// <param name="Name">Column name.</param>
/// <param name="StoreType">Native type, lower case, normalized by the provider (<c>varchar(64)</c>, <c>bigint</c>).</param>
/// <param name="Nullable">Accepts NULL.</param>
/// <param name="Identity">Server-generated identity.</param>
/// <param name="DefaultSql">Default expression, when declared.</param>
public sealed record ColumnSchema(string Name, string StoreType, bool Nullable, bool Identity = false, string? DefaultSql = null)
{
    /// <summary>SQL Server identity seed, when recorded in the catalog.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public long? IdentitySeed { get; init; }

    /// <summary>SQL Server identity increment, when recorded in the catalog.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public long? IdentityIncrement { get; init; }

    /// <summary>Column comment.</summary>
    public string? Comment { get; init; }

    /// <summary>Collation, when declared.</summary>
    public string? Collation { get; init; }

    /// <summary>MySQL column character set; null leaves the existing or table default unchanged.</summary>
    public string? CharacterSet { get; init; }

    /// <summary>SQL Server sparse storage; null leaves the existing or default setting unmanaged.</summary>
    public bool? Sparse { get; init; }

    /// <summary>Former name (desired schemas only): the column is renamed instead of added.</summary>
    public string? PreviousName { get; init; }

    /// <summary>True for a JSON column stored as text; providers may add a validity check (SQL Server: <c>ISJSON</c>). Not compared by the diff.</summary>
    public bool Json { get; init; }

    /// <summary>
    /// MySQL <c>ON UPDATE</c> value of a timestamp column (<c>CURRENT_TIMESTAMP</c>, optionally with a precision), as read
    /// from the catalog. Kept through backup and restore and when schema sync restates the column; not compared by the diff.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? OnUpdateSql { get; init; }

    /// <summary>
    /// True for a <see cref="System.Guid"/> column of a model (desired schemas only). Providers that store a Guid in a
    /// general type (SQLite: <c>BLOB</c>) need it to pick a default existing rows can be read with. Not compared by the diff.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsGuid { get; init; }

    /// <summary>
    /// The kind of date, time or duration a model column holds (desired schemas only). Providers that store it as text
    /// (SQLite) need it to pick a default existing rows can be read with. Not compared by the diff.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DataType? TimeType { get; init; }

    /// <summary>
    /// The text or bytes that mean "nothing" in a model column whose type is stored in a form of its own: the default
    /// existing rows get when the column is added as required. Only for desired schemas; not compared by the diff.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public object? EmptyValue { get; init; }
}

/// <summary>An index of the database that table sync leaves alone (<see cref="TableSchema.UnmanagedIndexes"/>).</summary>
/// <param name="Name">Index name.</param>
/// <param name="Kind">What makes it so: <c>partial</c>, <c>expression</c>, <c>fulltext</c>, <c>spatial</c>, <c>prefix</c>, <c>collated</c>, <c>invalid</c>, or the access method (<c>gin</c>, <c>columnstore</c>, ...).</param>
public sealed record UnmanagedIndex(string Name, string Kind);

/// <summary>An index.</summary>
/// <param name="Name">Index name.</param>
/// <param name="Unique">Unique index.</param>
/// <param name="Columns">Key columns in order.</param>
public sealed record IndexSchema(string Name, bool Unique, IReadOnlyList<string> Columns)
{
    /// <summary>The index backs a UNIQUE constraint (PostgreSQL, SQL Server). Table sync matches it but never drops it.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool UniqueConstraint { get; init; }

    /// <summary>Descending flags per key column (empty = all ascending).</summary>
    public IReadOnlyList<bool> Descending { get; init; } = [];

    /// <summary>Covering columns.</summary>
    public IReadOnlyList<string> Include { get; init; } = [];

    /// <summary>
    /// Key columns that allow NULL. A unique index ignores rows with a NULL key column on MySQL, PostgreSQL and SQLite;
    /// providers that would treat NULLs as equal (SQL Server) filter those rows out so the model means the same
    /// everywhere. Not compared by the diff.
    /// </summary>
    public IReadOnlyList<string> NullableColumns { get; init; } = [];

    /// <summary>
    /// True when <see cref="NullableColumns"/> was read from the index itself: SQL Server reports the NULL filter of a
    /// unique index. The diff then compares the list with the model's, so a unique index that lost its filter (or has
    /// one it should not have) is replaced. False for a model's index and on providers that need no filter.
    /// </summary>
    public bool NullFilterKnown { get; init; }

    /// <summary>
    /// The condition of a partial index (<c>CREATE INDEX ... WHERE filter</c>), as SQL of the target database. Set from the
    /// model only; such an index is matched with the database by name. Never part of a backup.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? Filter { get; init; }

    /// <summary>A full-text index. Set from the model only; matched with the database by name. Never part of a backup.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool FullText { get; init; }

    /// <summary>True for an index table sync only creates and then recognises by its name (partial, full-text).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool MatchedByName => Filter is not null || FullText;

    /// <summary>
    /// Structural equality on name-insensitive content (columns, uniqueness, directions, include, and the NULL filter of a
    /// unique index where one side read it from the catalog).
    /// </summary>
    public bool SameShape(IndexSchema other) =>
        Unique == other.Unique &&
        (!Unique || !(NullFilterKnown || other.NullFilterKnown) ||
         NullableColumns.Order(StringComparer.OrdinalIgnoreCase).SequenceEqual(other.NullableColumns.Order(StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase)) &&
        Columns.SequenceEqual(other.Columns, StringComparer.OrdinalIgnoreCase) &&
        Include.Order(StringComparer.OrdinalIgnoreCase).SequenceEqual(other.Include.Order(StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase) &&
        (Descending.Count == 0 ? new bool[Columns.Count] : Descending).SequenceEqual(other.Descending.Count == 0 ? new bool[other.Columns.Count] : other.Descending);
}

/// <summary>A foreign key.</summary>
/// <param name="Name">Constraint name.</param>
/// <param name="Columns">Referencing columns.</param>
/// <param name="ReferencedTable">Referenced table.</param>
/// <param name="ReferencedColumns">Referenced columns.</param>
public sealed record ForeignKeySchema(string Name, IReadOnlyList<string> Columns, string ReferencedTable, IReadOnlyList<string> ReferencedColumns)
{
    /// <summary>Referenced table's schema.</summary>
    public string? ReferencedSchema { get; init; }

    /// <summary>Action on delete.</summary>
    public ForeignKeyAction OnDelete { get; init; } = ForeignKeyAction.Restrict;

    /// <summary>Action on update.</summary>
    public ForeignKeyAction OnUpdate { get; init; } = ForeignKeyAction.Restrict;

    /// <summary>Structural equality ignoring the name.</summary>
    public bool SameShape(ForeignKeySchema other) =>
        Columns.SequenceEqual(other.Columns, StringComparer.OrdinalIgnoreCase) &&
        string.Equals(ReferencedSchema, other.ReferencedSchema, StringComparison.Ordinal) &&
        string.Equals(ReferencedTable, other.ReferencedTable, StringComparison.OrdinalIgnoreCase) &&
        ReferencedColumns.SequenceEqual(other.ReferencedColumns, StringComparer.OrdinalIgnoreCase) &&
        Normalize(OnDelete) == Normalize(other.OnDelete) && Normalize(OnUpdate) == Normalize(other.OnUpdate);

    // RESTRICT and NO ACTION behave the same for CL.Data's purposes; databases report either.
    private static ForeignKeyAction Normalize(ForeignKeyAction action) => action == ForeignKeyAction.NoAction ? ForeignKeyAction.Restrict : action;
}

/// <summary>Base for opaque provider-native live catalog metadata. Providers consume only their own metadata type.</summary>
public abstract record ProviderSchemaMetadata;

/// <summary>A table: columns, primary key, indexes, foreign keys and provider options.</summary>
/// <param name="Name">Table name.</param>
/// <param name="Schema">Schema, where the provider has schemas.</param>
/// <param name="Columns">Columns in order.</param>
/// <param name="PrimaryKey">Primary-key columns in order.</param>
public sealed record TableSchema(string Name, string? Schema, IReadOnlyList<ColumnSchema> Columns, IReadOnlyList<string> PrimaryKey)
{
    /// <summary>Opaque live-catalog metadata for provider-specific schema operations. Not serialized or included in portable backups.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public ProviderSchemaMetadata? NativeMetadata { get; init; }

    /// <summary>Indexes (not including the primary key).</summary>
    public IReadOnlyList<IndexSchema> Indexes { get; init; } = [];

    /// <summary>Foreign keys.</summary>
    public IReadOnlyList<ForeignKeySchema> ForeignKeys { get; init; } = [];

    /// <summary>
    /// Indexes the database has that the model cannot describe by shape (partial, expression, full-text, spatial, a key
    /// on a column prefix, another access method). Table sync never changes or drops them. Read from the catalog only.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<UnmanagedIndex> UnmanagedIndexes { get; init; } = [];

    /// <summary>Provider table options (MySQL engine/charset/collation, ...).</summary>
    public IReadOnlyDictionary<string, string> Options { get; init; } = new Dictionary<string, string>();

    /// <summary>Table comment.</summary>
    public string? Comment { get; init; }

    /// <summary>The exact catalog column, or a unique case-insensitive match.</summary>
    public ColumnSchema? Column(string name)
    {
        ColumnSchema? match = null;
        var count = 0;
        foreach (var column in Columns)
        {
            if (column.Name == name) return column;
            if (string.Equals(column.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                match = column;
                count++;
            }
        }
        return count == 1 ? match : null;
    }
}

/// <summary>A schema change. The hierarchy is closed: DDL generators handle every case.</summary>
public closed record SchemaChange(string Table, string? Schema)
{
    /// <summary>Short human-readable description (drift reports, logs).</summary>
    public string Describe() => this switch
    {
        CreateTableChange c => $"create table {c.Table}",
        PrimaryKeyDrift p => $"primary key of {p.Table} differs: ({string.Join(", ", p.Actual)}) -> ({string.Join(", ", p.Desired)}), explicit migration required",
        AddColumnChange a => $"add column {a.Table}.{a.Column.Name} {a.Column.StoreType}",
        AlterColumnChange a => $"alter column {a.Table}.{a.To.Name}: {a.From.StoreType}{(a.From.Nullable ? " null" : " not null")} -> {a.To.StoreType}{(a.To.Nullable ? " null" : " not null")}",
        RenameColumnChange r => $"rename column {r.Table}.{r.From} -> {r.To}",
        DropColumnChange d => $"drop column {d.Table}.{d.Column}",
        CreateIndexChange i => $"create {(i.Index.Unique ? "unique " : "")}index {i.Index.Name} on {i.Table}",
        DropIndexChange d => $"drop index {d.Name} on {d.Table}",
        AddForeignKeyChange f => $"add foreign key {f.ForeignKey.Name} on {f.Table}",
        DropForeignKeyChange d => $"drop foreign key {d.Name} on {d.Table}",
    };
}

/// <summary>A changed primary key requires an explicit migration.</summary>
public sealed record PrimaryKeyDrift(string Table, string? Schema, IReadOnlyList<string> Actual, IReadOnlyList<string> Desired) : SchemaChange(Table, Schema);

/// <summary>Create a table.</summary>
public sealed record CreateTableChange(TableSchema Definition) : SchemaChange(Definition.Name, Definition.Schema);

/// <summary>Add a column.</summary>
public sealed record AddColumnChange(string Table, string? Schema, ColumnSchema Column) : SchemaChange(Table, Schema);

/// <summary>Change a column's type or nullability. <see cref="Desired"/> is the full target table (SQLite rebuilds it).</summary>
public sealed record AlterColumnChange(string Table, string? Schema, ColumnSchema From, ColumnSchema To, TableSchema Desired) : SchemaChange(Table, Schema);

/// <summary>Rename a column.</summary>
public sealed record RenameColumnChange(string Table, string? Schema, string From, string To) : SchemaChange(Table, Schema);

/// <summary>Drop a column. <see cref="Desired"/> is the full target table (for providers that rebuild).</summary>
public sealed record DropColumnChange(string Table, string? Schema, string Column, TableSchema Desired) : SchemaChange(Table, Schema);

/// <summary>Create an index.</summary>
public sealed record CreateIndexChange(string Table, string? Schema, IndexSchema Index) : SchemaChange(Table, Schema);

/// <summary>Drop an index.</summary>
public sealed record DropIndexChange(string Table, string? Schema, string Name) : SchemaChange(Table, Schema);

/// <summary>Add a foreign key. <see cref="Desired"/> is the full target table (SQLite rebuilds it).</summary>
public sealed record AddForeignKeyChange(string Table, string? Schema, ForeignKeySchema ForeignKey, TableSchema Desired) : SchemaChange(Table, Schema);

/// <summary>Drop a foreign key. <see cref="Desired"/> is the full target table (SQLite rebuilds it).</summary>
public sealed record DropForeignKeyChange(string Table, string? Schema, string Name, TableSchema Desired) : SchemaChange(Table, Schema);
