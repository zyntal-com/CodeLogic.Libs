using CL.Data.Errors;
using CL.Data.MySql;
using CL.Data.Schema;
using CL.Data.Sql;
using CodeLogic.Core.Results;

namespace Data.MySql.Tests;

/// <summary>
/// MySQL reports a literal column default as its bare value and an expression default as escaped text; the introspector
/// turns both into SQL that is valid after <c>DEFAULT</c>, so a backed-up table can be created again.
/// </summary>
[Collection("mysql")]
public sealed class MySqlDefaultTests(MySqlFixture fixture)
{
    [Theory]
    [InlineData(null, "", "varchar(20)", null)]
    [InlineData("", "", "varchar(20)", "''")]
    [InlineData("it's", "", "varchar(20)", "'it''s'")]
    [InlineData(@"a\b", "", "varchar(20)", @"'a\\b'")]
    [InlineData("NULL", "", "varchar(20)", "'NULL'")]
    [InlineData("12", "", "varchar(5)", "'12'")]
    [InlineData("5", "", "int", "5")]
    [InlineData("-3", "", "int unsigned", "-3")]
    [InlineData("1.50", "", "decimal(10,2)", "1.50")]
    [InlineData("0", "", "tinyint(1)", "0")]
    [InlineData("b'1'", "", "bit(1)", "b'1'")]
    [InlineData("0x", "", "binary(16)", "''")]
    [InlineData("0x41", "", "varbinary(4)", "0x41")]
    [InlineData("1970-01-01 00:00:00", "", "datetime(6)", "'1970-01-01 00:00:00'")]
    [InlineData("a", "", "enum('a','b')", "'a'")]
    [InlineData("CURRENT_TIMESTAMP", "DEFAULT_GENERATED", "timestamp", "CURRENT_TIMESTAMP")]
    [InlineData("CURRENT_TIMESTAMP(6)", "DEFAULT_GENERATED on update CURRENT_TIMESTAMP(6)", "datetime(6)", "CURRENT_TIMESTAMP(6)")]
    [InlineData("uuid()", "DEFAULT_GENERATED", "char(36)", "(uuid())")]
    [InlineData("(1 + 2)", "DEFAULT_GENERATED", "int", "((1 + 2))")]
    [InlineData(@"_utf8mb4\'\'", "DEFAULT_GENERATED", "text", "('')")]
    [InlineData(@"_utf8mb4\'{}\'", "DEFAULT_GENERATED", "json", "('{}')")]
    [InlineData(@"concat(_utf8mb4\'a\',_utf8mb4\'b\\\\c\')", "DEFAULT_GENERATED", "varchar(30)", @"(concat('a','b\\c'))")]
    public void Column_defaults_become_valid_sql(string? reported, string extra, string type, string? expected) =>
        Assert.Equal(expected, MySqlSchemaIntrospector.DefaultSql(reported, extra, type));

    private static string TempDirectory() => Path.Combine(Path.GetTempPath(), "cl-data-mysql-" + Guid.NewGuid().ToString("N")[..8]);

    [SkippableFact]
    public async Task A_table_with_literal_and_expression_defaults_is_read_backed_up_and_restored()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);
        var db = fixture.Db;
        (await db.ExecuteSqlAsync(SqlText.Raw("DROP TABLE IF EXISTS my_defaults"))).ValueOrThrow();
        (await db.ExecuteSqlAsync(SqlText.Raw("""
            CREATE TABLE my_defaults (
                id int PRIMARY KEY,
                empty_text varchar(20) NOT NULL DEFAULT '',
                quoted varchar(20) NOT NULL DEFAULT 'it''s',
                digits varchar(5) NOT NULL DEFAULT '12',
                null_word varchar(10) NOT NULL DEFAULT 'NULL',
                no_default varchar(10) NULL,
                guid_bytes binary(16) NOT NULL DEFAULT '',
                bytes varbinary(4) NOT NULL DEFAULT 0x41,
                qty int NOT NULL DEFAULT 5,
                below int NOT NULL DEFAULT -3,
                price decimal(10,2) NOT NULL DEFAULT 1.50,
                flag tinyint(1) NOT NULL DEFAULT 0,
                bits bit(1) NOT NULL DEFAULT b'1',
                epoch datetime(6) NOT NULL DEFAULT '1970-01-01 00:00:00',
                made datetime(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
                stamp timestamp NULL DEFAULT CURRENT_TIMESTAMP,
                body text NOT NULL DEFAULT (''),
                doc json NOT NULL DEFAULT ('{}'),
                code char(36) NOT NULL DEFAULT (uuid()),
                total int NOT NULL DEFAULT (1 + 2),
                mood enum('a','b') NOT NULL DEFAULT 'a')
            """))).ValueOrThrow();
        (await db.ExecuteSqlAsync(SqlText.Raw("INSERT INTO my_defaults (id, made, stamp, code) VALUES (1, '2026-01-02 03:04:05.123456', '2026-01-02 03:04:05', 'fixed')"))).ValueOrThrow();

        async Task<Dictionary<string, string?>> DefaultsAsync() =>
            (await db.Provider.Introspector!.ReadTableAsync(db, "my_defaults")).ValueOrThrow()!.Columns.ToDictionary(c => c.Name, c => c.DefaultSql);
        var before = await DefaultsAsync();
        Assert.Equal(new Dictionary<string, string?>
        {
            ["id"] = null, ["empty_text"] = "''", ["quoted"] = "'it''s'", ["digits"] = "'12'", ["null_word"] = "'NULL'", ["no_default"] = null,
            ["guid_bytes"] = "''", ["bytes"] = "0x41", ["qty"] = "5", ["below"] = "-3", ["price"] = "1.50", ["flag"] = "0", ["bits"] = "b'1'",
            ["epoch"] = "'1970-01-01 00:00:00.000000'", ["made"] = "CURRENT_TIMESTAMP(6)", ["stamp"] = "CURRENT_TIMESTAMP",
            ["body"] = "('')", ["doc"] = "('{}')", ["code"] = "(uuid())", ["total"] = "((1 + 2))", ["mood"] = "'a'",
        }, before);

        async Task<string> RowAsync(int id) => (await db.SqlScalarAsync<string>(
            $"SELECT CONCAT_WS('|', empty_text, quoted, digits, null_word, HEX(guid_bytes), HEX(bytes), qty, below, price, flag, bits + 0, epoch, made, stamp, body, doc, code, total, mood) FROM my_defaults WHERE id = {id}")).ValueOrThrow()!;
        var row = await RowAsync(1);
        var directory = TempDirectory();
        try
        {
            (await db.Backup.BackupAsync(directory, ["my_defaults"])).ValueOrThrow();
            (await db.Backup.RestoreAsync(directory)).ValueOrThrow();

            Assert.Equal(before, await DefaultsAsync());
            Assert.Equal(row, await RowAsync(1));
            // The restored defaults still fill a new row.
            (await db.ExecuteSqlAsync(SqlText.Raw("INSERT INTO my_defaults (id, made, stamp, code) VALUES (2, '2026-01-02 03:04:05.123456', '2026-01-02 03:04:05', 'fixed')"))).ValueOrThrow();
            Assert.Equal(row, await RowAsync(2));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
            (await db.ExecuteSqlAsync(SqlText.Raw("DROP TABLE IF EXISTS my_defaults"))).ValueOrThrow();
        }
    }

    [SkippableFact]
    public async Task A_default_the_manifest_check_refuses_fails_before_the_table_is_dropped()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);
        var db = fixture.Db;
        (await db.ExecuteSqlAsync(SqlText.Raw("DROP TABLE IF EXISTS my_refused"))).ValueOrThrow();
        (await db.ExecuteSqlAsync(SqlText.Raw(@"CREATE TABLE my_refused (id int PRIMARY KEY, path varchar(20) NOT NULL DEFAULT 'a\\b')"))).ValueOrThrow();
        (await db.ExecuteSqlAsync(SqlText.Raw("INSERT INTO my_refused (id) VALUES (1)"))).ValueOrThrow();
        var directory = TempDirectory();
        try
        {
            (await db.Backup.BackupAsync(directory, ["my_refused"])).ValueOrThrow();
            // Backslash escapes depend on the server's SQL mode, so the manifest check does not accept them.
            var restored = await db.Backup.RestoreAsync(directory);
            Assert.Equal(DataErrors.ValidationCode, restored.Error!.Code);
            Assert.Equal(@"a\b", (await db.SqlScalarAsync<string>(SqlText.Raw("SELECT path FROM my_refused WHERE id = 1"))).ValueOrThrow());
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
            (await db.ExecuteSqlAsync(SqlText.Raw("DROP TABLE IF EXISTS my_refused"))).ValueOrThrow();
        }
    }
}
