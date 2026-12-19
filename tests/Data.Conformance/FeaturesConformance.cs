using CL.Data;
using CL.Data.Errors;
using CL.Data.Query;
using CL.Data.Schema;
using CL.Data.Sql;
using CodeLogic.Core.Results;

namespace Data.Conformance;

/// <summary>Durations beyond what the databases' time types hold.</summary>
[Table(Name = "f_spans")]
public sealed class FSpan
{
    /// <summary>Key.</summary>
    [Column(Primary = true)] public int Id { get; set; }
    /// <summary>A duration stored as ticks.</summary>
    [Column(Converter = typeof(CL.Data.Mapping.Conversion.TimeSpanTicksConverter))] public TimeSpan Length { get; set; }
}

/// <summary>Features added after the seventh audit, on every database.</summary>
public abstract partial class FeaturesConformance(ProviderFixture fixture) : ConformanceSuite(fixture)
{
    private static CL.Data.Mapping.EntityMap Map<T>() => CL.Data.Mapping.EntityAccessorRegistry.Get<T>().ValueOrThrow().Map;

    private async Task DropAsync(string table) =>
        (await Db.ExecuteSqlAsync($"DROP TABLE IF EXISTS {Sql.Identifier(table)}")).ValueOrThrow();

    private async Task FreshAsync<T>()
    {
        await DropAsync(Map<T>().GetNames(Db.NamingPolicy).Table);
        (await Db.Schema.SyncAsync<T>(new SchemaSyncOptions { Level = SchemaSyncLevel.Safe, Force = true })).ValueOrThrow();
    }

    private async Task SeedItemsAsync(int count = 3)
    {
        await FreshAsync<R7Item>();
        (await Db.Repository<R7Item>().InsertManyAsync(Enumerable.Range(1, count)
            .Select(i => new R7Item { Id = i, Code = "c" + i, Age = i * 10, Score = i % 2 == 0 ? null : i, Balance = i, Ratio = i }).ToList())).ValueOrThrow();
    }

    [SkippableFact]
    public async Task A_set_based_write_without_a_filter_needs_AllRows()
    {
        RequireProvider();
        await SeedItemsAsync();
        Assert.Equal(DataErrors.ValidationCode, (await Db.Query<R7Item>().UpdateAsync(x => new R7Item { Age = 1 })).Error?.Code);
        Assert.Equal(DataErrors.ValidationCode, (await Db.Query<R7Item>().DeleteAsync()).Error?.Code);
        Assert.Equal(DataErrors.ValidationCode, (await Db.Query<R7Item>().UpdateAndGetAsync(x => new R7Item { Age = 1 })).Error?.Code);
        Assert.Equal(3L, (await Db.Query<R7Item>().Where(x => x.Age > 1).CountAsync()).ValueOrThrow());

        Assert.Equal(1, (await Db.Query<R7Item>().Where(x => x.Id == 1).UpdateAsync(x => new R7Item { Age = 1 })).ValueOrThrow());
        // A batch delete is limited by Take, which is a statement of intent too.
        Assert.Equal(1, (await Db.Query<R7Item>().OrderBy(x => x.Id).Take(1).DeleteAsync()).ValueOrThrow());
        Assert.Equal(2, (await Db.Query<R7Item>().AllRows().UpdateAsync(x => new R7Item { Age = 5 })).ValueOrThrow());
        Assert.Equal(2, (await Db.Query<R7Item>().AllRows().DeleteAsync()).ValueOrThrow());
    }

    [SkippableFact]
    public async Task Single_expects_exactly_one_row()
    {
        RequireProvider();
        await SeedItemsAsync();
        Assert.Equal(2, (await Db.Query<R7Item>().SingleAsync(x => x.Code == "c2")).ValueOrThrow().Id);
        Assert.Null((await Db.Query<R7Item>().SingleOrDefaultAsync(x => x.Code == "none")).ValueOrThrow());
        Assert.Equal(DataErrors.NotFoundCode, (await Db.Query<R7Item>().SingleAsync(x => x.Code == "none")).Error?.Code);
        Assert.Equal(DataErrors.ValidationCode, (await Db.Query<R7Item>().SingleOrDefaultAsync(x => x.Age > 10)).Error?.Code);
        Assert.Equal(DataErrors.ValidationCode, (await Db.Query<R7Item>().SingleAsync()).Error?.Code);
    }

    [SkippableFact]
    public async Task Raw_sql_takes_lists_and_nested_fragments()
    {
        RequireProvider();
        await SeedItemsAsync(5);
        int[] ids = [1, 3, 5, 99];
        var some = (await Db.SqlQueryAsync<int>($"SELECT {Sql.Identifier("Id")} FROM r7_items WHERE {Sql.Identifier("Id")} IN {Sql.In(ids)} ORDER BY 1")).ValueOrThrow();
        Assert.Equal([1, 3, 5], some);
        string[] codes = ["c1", "x'); DROP TABLE r7_items; --"];
        Assert.Equal(1, (await Db.SqlScalarAsync<int>($"SELECT COUNT(*) FROM r7_items WHERE {Sql.Identifier("Code")} IN {Sql.In(codes)}")).ValueOrThrow());
        // An empty list is valid SQL and matches nothing.
        Assert.Equal(0, (await Db.SqlScalarAsync<int>($"SELECT COUNT(*) FROM r7_items WHERE {Sql.Identifier("Id")} IN {Sql.In(Array.Empty<int>())}")).ValueOrThrow());
        Assert.Equal(0, (await Db.SqlScalarAsync<int>($"SELECT COUNT(*) FROM r7_items WHERE {Sql.Identifier("Code")} IN {Sql.In(Array.Empty<string>())}")).ValueOrThrow());

        // Fragments compose; their values stay parameters and are numbered after the outer ones.
        var minimum = 20;
        SqlText old = $"{Sql.Identifier("Age")} >= {minimum}";
        SqlText listed = $"{Sql.Identifier("Id")} IN {Sql.In(ids)}";
        var code = "c3";
        var both = (await Db.SqlQueryAsync<int>($"SELECT {Sql.Identifier("Id")} FROM r7_items WHERE {Sql.Identifier("Code")} <> {code} AND {old} AND {listed} ORDER BY 1")).ValueOrThrow();
        Assert.Equal([5], both);
    }

    [SkippableFact]
    public async Task A_duration_stored_as_ticks_has_no_range_limit()
    {
        RequireProvider();
        await FreshAsync<FSpan>();
        FSpan[] rows =
        [
            new() { Id = 1, Length = TimeSpan.FromDays(400) },
            new() { Id = 2, Length = TimeSpan.FromHours(-30) },
            new() { Id = 3, Length = TimeSpan.FromTicks(1) },
        ];
        (await Db.Repository<FSpan>().InsertManyAsync(rows)).ValueOrThrow();
        var read = (await Db.Query<FSpan>().OrderBy(x => x.Length).ToListAsync()).ValueOrThrow();
        Assert.Equal([2, 3, 1], read.Select(x => x.Id));
        Assert.Equal(rows.OrderBy(x => x.Length).Select(x => x.Length), read.Select(x => x.Length));
        var day = TimeSpan.FromDays(1);
        Assert.Equal(1L, (await Db.Query<FSpan>().Where(x => x.Length > day).CountAsync()).ValueOrThrow());
    }

    [SkippableFact]
    public async Task Constraint_errors_name_the_constraint_or_its_columns()
    {
        RequireProvider();
        await DropAsync("f_con");
        await DropAsync("f_con_parent");
        try
        {
            (await Db.ExecuteSqlAsync($"CREATE TABLE f_con_parent (id INT PRIMARY KEY)")).ValueOrThrow();
            (await Db.ExecuteSqlAsync($"CREATE TABLE f_con (id INT PRIMARY KEY, email VARCHAR(50) NOT NULL, parent_id INT NULL, CONSTRAINT uq_f_con_email UNIQUE (email), CONSTRAINT fk_f_con_parent FOREIGN KEY (parent_id) REFERENCES f_con_parent (id))")).ValueOrThrow();
            var secret = "secret@example.com";
            (await Db.ExecuteSqlAsync($"INSERT INTO f_con (id, email) VALUES (1, {secret})")).ValueOrThrow();
            var sqlite = Db.Provider.Name == "sqlite";

            var duplicate = await Db.ExecuteSqlAsync($"INSERT INTO f_con (id, email) VALUES (2, {secret})");
            Assert.Equal(DataErrors.DuplicateKeyCode, duplicate.Error?.Code);
            var unique = DataErrors.ConstraintOf(duplicate.Error);
            Assert.NotNull(unique);
            if (sqlite) Assert.Equal(("f_con", "email"), (unique.Table, Assert.Single(unique.Columns)));
            else Assert.Equal("uq_f_con_email", unique.Name);
            // The value that collided is not part of the error.
            Assert.DoesNotContain("secret", duplicate.Error!.Details);

            var orphan = await Db.ExecuteSqlAsync($"INSERT INTO f_con (id, email, parent_id) VALUES (3, 'b', 77)");
            Assert.Equal(DataErrors.ForeignKeyViolationCode, orphan.Error?.Code);
            if (sqlite) Assert.Null(DataErrors.ConstraintOf(orphan.Error));   // SQLite does not say which key
            else Assert.Equal("fk_f_con_parent", DataErrors.ConstraintOf(orphan.Error)?.Name);

            var missing = await Db.ExecuteSqlAsync($"INSERT INTO f_con (id, email) VALUES (4, NULL)");
            Assert.Equal(DataErrors.ConstraintViolationCode, missing.Error?.Code);
            Assert.Equal("email", Assert.Single(DataErrors.ConstraintOf(missing.Error)!.Columns));

            // A wrapped error still gives its constraint; an unrelated one gives none.
            Assert.NotNull(DataErrors.ConstraintOf(DataErrors.TransactionAborted(duplicate.Error!)));
            Assert.Null(DataErrors.ConstraintOf(DataErrors.Validation("no")));
        }
        finally
        {
            await DropAsync("f_con");
            await DropAsync("f_con_parent");
        }
    }
}
