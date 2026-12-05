using CL.Data.Backup;
using CL.Data.Errors;
using CL.Data.Sql;
using CodeLogic.Core.Results;

namespace Data.PostgreSql.Tests;

/// <summary>
/// Backup and restore of column types Npgsql has no plain value for, or does not accept a text parameter for: they travel
/// as PostgreSQL's text form and are cast back to the column's type.
/// </summary>
[Collection("postgresql")]
public sealed class PostgreSqlRestoreTests(PostgreSqlFixture fixture)
{
    private static string TempDirectory() => Path.Combine(Path.GetTempPath(), "cl-data-pg-" + Guid.NewGuid().ToString("N")[..8]);

    private const string Columns =
        "id, doc, raw, markup, numbers, names, address, span, pause, at_zone, mood, amount, born, seen, flag, note";

    [SkippableFact]
    public async Task Native_types_round_trip_through_backup_and_restore()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);
        var db = fixture.Db;
        (await db.ExecuteSqlAsync(SqlText.Raw("DROP TABLE IF EXISTS pg_native_types"))).ValueOrThrow();
        (await db.ExecuteSqlAsync(SqlText.Raw("DROP TYPE IF EXISTS pg_native_mood"))).ValueOrThrow();
        (await db.ExecuteSqlAsync(SqlText.Raw("CREATE TYPE pg_native_mood AS ENUM ('sad', 'ok', 'happy')"))).ValueOrThrow();
        (await db.ExecuteSqlAsync(SqlText.Raw("""
            CREATE TABLE pg_native_types (
                id integer PRIMARY KEY,
                doc jsonb NOT NULL,
                raw json NULL,
                markup xml NULL,
                numbers integer[] NULL,
                names varchar(20)[] NULL,
                address inet NULL,
                span int4range NULL,
                pause interval NULL,
                at_zone time(3) with time zone NULL,
                mood pg_native_mood NULL,
                amount numeric(12,3) NOT NULL DEFAULT 0,
                born date NULL,
                seen timestamptz(6) NULL,
                flag boolean NOT NULL DEFAULT false,
                note text NULL)
            """))).ValueOrThrow();
        (await db.ExecuteSqlAsync(SqlText.Raw("""
            INSERT INTO pg_native_types VALUES
              (1, '{"a": [1, 2], "b": "it''s"}', '{"k":  1}', '<a>x</a>', '{1,2,NULL}', '{"a b","c,d",NULL}', '192.168.1.10/24', '[1,5)',
               '1 year 2 mons 3 days 04:05:06', '12:30:00.123+02', 'happy', 12.345, '2026-01-31', '2026-10-31 12:30:15.123456+00', true, 'text'),
              (2, '[]', NULL, NULL, '{}', NULL, NULL, 'empty', NULL, NULL, NULL, 0, NULL, NULL, false, NULL)
            """))).ValueOrThrow();

        async Task<List<string>> DumpAsync() =>
            (await db.SqlQueryAsync<string>(SqlText.Raw($"SELECT CAST(ROW({Columns}) AS text) FROM pg_native_types ORDER BY id"))).ValueOrThrow().ToList();
        var before = await DumpAsync();
        var directory = TempDirectory();
        try
        {
            (await db.Backup.BackupAsync(directory, ["pg_native_types"])).ValueOrThrow();
            (await db.ExecuteSqlAsync(SqlText.Raw("DELETE FROM pg_native_types"))).ValueOrThrow();
            (await db.Backup.RestoreAsync(directory)).ValueOrThrow();
            Assert.Equal(before, await DumpAsync());

            // A backup written before these types were read as text held jsonb as plain strings already: same file.
            var types = System.Text.Json.Nodes.JsonNode.Parse(File.ReadLines(Directory.GetFiles(directory, "*.jsonl")[0]).First())!["types"]!.AsArray();
            Assert.Equal("string", types[1]!.GetValue<string>());
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
            (await db.ExecuteSqlAsync(SqlText.Raw("DROP TABLE IF EXISTS pg_native_types"))).ValueOrThrow();
            (await db.ExecuteSqlAsync(SqlText.Raw("DROP TYPE IF EXISTS pg_native_mood"))).ValueOrThrow();
        }
    }

    [SkippableFact]
    public async Task A_table_with_a_generated_column_is_refused_before_it_is_dropped()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);
        var db = fixture.Db;
        (await db.ExecuteSqlAsync(SqlText.Raw("DROP TABLE IF EXISTS pg_generated"))).ValueOrThrow();
        (await db.ExecuteSqlAsync(SqlText.Raw("CREATE TABLE pg_generated (id integer PRIMARY KEY, qty integer NOT NULL, doubled integer GENERATED ALWAYS AS (qty * 2) STORED)"))).ValueOrThrow();
        (await db.ExecuteSqlAsync(SqlText.Raw("INSERT INTO pg_generated (id, qty) VALUES (1, 21)"))).ValueOrThrow();
        var directory = TempDirectory();
        try
        {
            (await db.Backup.BackupAsync(directory, ["pg_generated"])).ValueOrThrow();
            // The generation expression names a column: it cannot be recreated from a manifest, and the value cannot be inserted.
            var restored = await db.Backup.RestoreAsync(directory);
            Assert.Equal(DataErrors.ValidationCode, restored.Error!.Code);
            Assert.Equal(42L, (await db.SqlScalarAsync<long>(SqlText.Raw("SELECT doubled FROM pg_generated WHERE id = 1"))).ValueOrThrow());
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
            (await db.ExecuteSqlAsync(SqlText.Raw("DROP TABLE IF EXISTS pg_generated"))).ValueOrThrow();
        }
    }
}
