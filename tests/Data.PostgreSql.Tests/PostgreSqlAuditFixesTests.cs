using CL.Data.Configuration;
using CL.Data.Errors;
using CL.Data.Execution;
using CL.Data.PostgreSql;
using CL.Data.Sql;
using CodeLogic.Core.Results;
using Data.Conformance;

namespace Data.PostgreSql.Tests;

/// <summary>Bookkeeping tables in a configured schema, the smallest pool, and table names that differ only by case.</summary>
[Collection("postgresql")]
public sealed class PostgreSqlAuditFixesExtraTests(PostgreSqlFixture fixture)
{
    private Database Open(string schema, int maxPoolSize = 10) => Database.Create("audit-" + Guid.NewGuid().ToString("N")[..8], fixture.Provider,
        new DataConnectionConfig
        {
            Provider = "postgresql", ConnectionString = fixture.Db.Config.ConnectionString, MinPoolSize = 0, MaxPoolSize = maxPoolSize,
            PostgreSql = new PostgreSqlOptions { DefaultSchema = schema },
        }).ValueOrThrow();

    private static DelegateMigration Migration(string table) => new("1.0.0", 1, "create " + table,
        (context, ct) => Run(context, $"CREATE TABLE {Sql.Table(table, context.Provider.GetDefaultSchema(context.Db.Config))} (id int PRIMARY KEY)", ct));

    private static async ValueTask<Result> Run(CL.Data.Migrations.IMigrationContext context, SqlText sql, CancellationToken ct)
    {
        var ran = await context.ExecuteAsync(sql, ct);
        return ran.IsFailure ? ran.Error! : Result.Success();
    }

    [SkippableFact]
    public async Task Migration_history_lives_in_the_configured_schema_whatever_the_search_path_holds()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);
        var schema = "audit_" + Guid.NewGuid().ToString("N")[..8];
        (await fixture.Db.ExecuteSqlAsync(SqlText.Raw($"CREATE SCHEMA {schema}"))).ValueOrThrow();
        // A same-named table on the search path, holding another application's history.
        (await fixture.Db.ExecuteSqlAsync(SqlText.Raw("DROP TABLE IF EXISTS public.cl_data_migrations"))).ValueOrThrow();
        await using var db = Open(schema);
        try
        {
            var runner = db.Migrations([Migration("audit_made")]);
            Assert.Single((await runner.PendingAsync()).ValueOrThrow());   // creates the history table in the schema

            (await fixture.Db.ExecuteSqlAsync(SqlText.Raw($"CREATE TABLE public.cl_data_migrations (LIKE {schema}.cl_data_migrations INCLUDING ALL)"))).ValueOrThrow();
            (await fixture.Db.ExecuteSqlAsync(SqlText.Raw(
                "INSERT INTO public.cl_data_migrations (id, description, checksum, applied_at) VALUES ('1.0.0/001', 'someone else', 'x', now())"))).ValueOrThrow();

            Assert.Single((await runner.PendingAsync()).ValueOrThrow());   // the other history does not count
            (await runner.MigrateAsync()).ValueOrThrow();
            Assert.Empty((await runner.PendingAsync()).ValueOrThrow());
            Assert.Single((await runner.AppliedAsync()).ValueOrThrow());

            Assert.Equal(1L, (await fixture.Db.SqlScalarAsync<long>(SqlText.Raw($"SELECT COUNT(*) FROM {schema}.cl_data_migrations"))).ValueOrThrow());
            Assert.Equal("someone else", (await fixture.Db.SqlScalarAsync<string>(SqlText.Raw("SELECT description FROM public.cl_data_migrations"))).ValueOrThrow());
        }
        finally
        {
            (await fixture.Db.ExecuteSqlAsync(SqlText.Raw($"DROP SCHEMA {schema} CASCADE"))).ValueOrThrow();
            (await fixture.Db.ExecuteSqlAsync(SqlText.Raw("DROP TABLE IF EXISTS public.cl_data_migrations"))).ValueOrThrow();
        }
    }

    [SkippableFact]
    public async Task Migrating_on_a_pool_of_one_connection_returns_a_validation_error_at_once()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);
        await using var db = Open("public", maxPoolSize: 1);
        var started = System.Diagnostics.Stopwatch.StartNew();
        var migrated = await db.Migrations([]).MigrateAsync();
        Assert.True(migrated.IsFailure);
        Assert.Equal(DataErrors.ValidationCode, migrated.Error!.Code);
        Assert.Contains("MaxPoolSize", migrated.Error.Message, StringComparison.Ordinal);
        Assert.True(started.Elapsed < TimeSpan.FromSeconds(5));

        await using var two = Open("public", maxPoolSize: 2);
        (await two.Migrations([]).MigrateAsync()).ValueOrThrow();
    }

    [SkippableFact]
    public async Task Backup_and_restore_keep_apart_tables_whose_names_differ_only_by_case()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);
        var db = fixture.Db;
        var directory = Path.Combine(Path.GetTempPath(), "cl-data-case-" + Guid.NewGuid().ToString("N")[..8]);
        foreach (var sql in new[]
        {
            "DROP TABLE IF EXISTS \"AuditCase\"", "DROP TABLE IF EXISTS auditcase",
            "CREATE TABLE \"AuditCase\" (id int PRIMARY KEY, v text NOT NULL)", "CREATE TABLE auditcase (id int PRIMARY KEY, v text NOT NULL)",
            "INSERT INTO \"AuditCase\" VALUES (1, 'upper')", "INSERT INTO auditcase VALUES (1, 'lower'), (2, 'lower too')",
        })
            (await db.ExecuteSqlAsync(SqlText.Raw(sql))).ValueOrThrow();
        try
        {
            var manifest = (await db.Backup.BackupAsync(directory, ["AuditCase", "auditcase"])).ValueOrThrow();
            Assert.Equal(2, manifest.Tables.Count);
            Assert.Equal(2, manifest.Tables.Select(t => t.File.ToUpperInvariant()).Distinct().Count());

            (await db.ExecuteSqlAsync(SqlText.Raw("DELETE FROM \"AuditCase\""))).ValueOrThrow();
            (await db.ExecuteSqlAsync(SqlText.Raw("DELETE FROM auditcase"))).ValueOrThrow();
            (await db.Backup.RestoreAsync(directory)).ValueOrThrow();

            Assert.Equal("upper", (await db.SqlScalarAsync<string>(SqlText.Raw("SELECT string_agg(v, ',' ORDER BY id) FROM \"AuditCase\""), SqlIntent.ReadPrimary)).ValueOrThrow());
            Assert.Equal("lower,lower too", (await db.SqlScalarAsync<string>(SqlText.Raw("SELECT string_agg(v, ',' ORDER BY id) FROM auditcase"), SqlIntent.ReadPrimary)).ValueOrThrow());
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
            (await db.ExecuteSqlAsync(SqlText.Raw("DROP TABLE IF EXISTS \"AuditCase\""))).ValueOrThrow();
            (await db.ExecuteSqlAsync(SqlText.Raw("DROP TABLE IF EXISTS auditcase"))).ValueOrThrow();
        }
    }
}
