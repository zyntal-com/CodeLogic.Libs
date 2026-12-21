using CL.Data;
using CL.Data.Configuration;
using CL.Data.Mapping;
using CL.Data.MySql;
using CL.Data.PostgreSql;
using CL.Data.Schema;
using CL.Data.Sql;
using CL.Data.SqlServer;
using CodeLogic.Core.Results;

namespace Data.Tests.Schema;

[Table(Name = "ddl_storage_hints")]
public sealed class StorageHinted
{
    [Column(Primary = true)] public int Id { get; set; }
    [MySqlColumn(Charset = "ascii", Collation = "ascii_bin")]
    [SqlServerColumn(Sparse = true, Collation = "Latin1_General_100_BIN2")]
    public string? Body { get; set; }
    [SqlServerColumn(Sparse = false)] public int? ExplicitDense { get; set; }
    [SqlServerColumn(Collation = "Latin1_General_100_BIN2")] public string? Unspecified { get; set; }
}

public sealed class ColumnStorageHintTests
{
    [Fact]
    public void Provider_hints_reach_DDL_without_leaking_to_other_providers()
    {
        var map = EntityAccessorRegistry.Get<StorageHinted>().ValueOrThrow().Map;
        var mysql = MySqlDataProvider.Instance;
        var sql = SqlServerDataProvider.Instance;
        var mysqlTable = SchemaBuilder.FromMap(map, mysql, new DataConnectionConfig()).ValueOrThrow();
        Assert.Equal("ascii", mysqlTable.Column("Body")!.CharacterSet);
        Assert.Null(mysqlTable.Column("Body")!.Sparse);
        Assert.Contains("`Body` varchar(255) CHARACTER SET ascii COLLATE ascii_bin NULL", mysql.Ddl.Generate(new CreateTableChange(mysqlTable))[0]);

        var sqlTable = SchemaBuilder.FromMap(map, sql, new DataConnectionConfig()).ValueOrThrow();
        Assert.True(sqlTable.Column("Body")!.Sparse);
        Assert.False(sqlTable.Column("ExplicitDense")!.Sparse);
        Assert.Null(sqlTable.Column("Unspecified")!.Sparse);
        Assert.Null(sqlTable.Column("Body")!.CharacterSet);
        Assert.Contains("[Body] nvarchar(255) COLLATE Latin1_General_100_BIN2 SPARSE NULL", sql.Ddl.Generate(new CreateTableChange(sqlTable))[0]);
        Assert.Throws<SqlRenderException>(() => sql.Ddl.Generate(new AddColumnChange("t", "dbo", new ColumnSchema("X", "int", false) { Sparse = true })));

        var pg = SchemaBuilder.FromMap(map, PostgreSqlDataProvider.Instance, new DataConnectionConfig()).ValueOrThrow();
        Assert.Null(pg.Column("Body")!.CharacterSet);
        Assert.Null(pg.Column("Body")!.Sparse);
    }

    [Fact]
    public void MySql_type_changes_preserve_unmanaged_character_encoding()
    {
        var from = new ColumnSchema("Body", "varchar(20)", true) { CharacterSet = "ascii", Collation = "ascii_bin" };
        var to = new ColumnSchema("Body", "varchar(40)", true);
        var desired = new TableSchema("t", null, [to], []);
        var change = new AlterColumnChange("t", null, from, to, desired);
        Assert.Contains("varchar(40) CHARACTER SET ascii COLLATE ascii_bin", Assert.Single(MySqlDataProvider.Instance.Ddl.Generate(change)));
    }

    [Fact]
    public void Explicit_storage_changes_require_full_sync_and_change_fingerprint()
    {
        var column = new ColumnSchema("Body", "varchar(255)", true) { CharacterSet = "ascii", Collation = "ascii_bin" };
        var desired = new TableSchema("t", null, [column], []);
        var actual = desired with { Columns = [column with { CharacterSet = "utf8mb4", Collation = "utf8mb4_bin" }] };
        Assert.NotEqual(SchemaBuilder.Fingerprint(actual), SchemaBuilder.Fingerprint(desired));
        Assert.IsType<AlterColumnChange>(Assert.Single(SchemaDiff.Compare(desired, actual, SchemaSyncLevel.Safe).Pending));
        var alter = Assert.IsType<AlterColumnChange>(Assert.Single(SchemaDiff.Compare(desired, actual, SchemaSyncLevel.Full).Apply));
        Assert.Equal("ALTER TABLE `t` MODIFY COLUMN `Body` varchar(255) CHARACTER SET ascii COLLATE ascii_bin NULL", Assert.Single(MySqlDataProvider.Instance.Ddl.Generate(alter)));
        // Nothing declared: the column's storage is left alone. A declared collation is applied without a character set too.
        Assert.True(SchemaDiff.Compare(desired with { Columns = [column with { CharacterSet = null, Collation = null }] }, actual, SchemaSyncLevel.Full).IsEmpty);
        var collated = desired with { Columns = [column with { CharacterSet = null }] };
        Assert.IsType<AlterColumnChange>(Assert.Single(SchemaDiff.Compare(collated, actual, SchemaSyncLevel.Safe).Pending));
        Assert.IsType<AlterColumnChange>(Assert.Single(SchemaDiff.Compare(collated, actual, SchemaSyncLevel.Full).Apply));
        Assert.NotEqual(SchemaBuilder.Fingerprint(collated), SchemaBuilder.Fingerprint(collated with { Columns = [column with { CharacterSet = null, Collation = null }] }));

        var dense = new TableSchema("t", "dbo", [new ColumnSchema("X", "int", true) { Sparse = false }], []);
        var sparse = dense with { Columns = [dense.Columns[0] with { Sparse = true }] };
        Assert.NotEqual(SchemaBuilder.Fingerprint(dense), SchemaBuilder.Fingerprint(sparse));
        Assert.IsType<AlterColumnChange>(Assert.Single(SchemaDiff.Compare(sparse, dense, SchemaSyncLevel.Safe).Pending));
        Assert.Equal("ALTER TABLE [dbo].[t] ALTER COLUMN [X] ADD SPARSE", Assert.Single(SqlServerDataProvider.Instance.Ddl.Generate(Assert.Single(SchemaDiff.Compare(sparse, dense, SchemaSyncLevel.Full).Apply))));
        Assert.Equal("ALTER TABLE [dbo].[t] ALTER COLUMN [X] DROP SPARSE", Assert.Single(SqlServerDataProvider.Instance.Ddl.Generate(Assert.Single(SchemaDiff.Compare(dense, sparse, SchemaSyncLevel.Full).Apply))));
        Assert.True(SchemaDiff.Compare(sparse with { Columns = [sparse.Columns[0] with { Sparse = null }] }, dense, SchemaSyncLevel.Full).IsEmpty);
    }
}
