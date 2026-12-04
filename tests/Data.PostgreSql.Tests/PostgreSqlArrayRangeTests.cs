using System.Linq.Expressions;
using CL.Data;
using CL.Data.Mapping;
using CL.Data.PostgreSql;
using CL.Data.Query;
using CL.Data.Sql;
using CL.Data.Translation;
using CodeLogic.Core.Results;
using NpgsqlTypes;

namespace Data.PostgreSql.Tests;

[Table(Name = "pg_array_range_conf")]
public partial class ArrayRangeRow
{
    [Column(Primary = true)] public int Id { get; set; }
    [PostgresColumn(Type = "integer[]")] public int[] Labels { get; set; } = [];
    [PostgresColumn(Type = "text[]")] public string?[] Names { get; set; } = [];
    [PostgresColumn(Type = "int4range")] public NpgsqlRange<int> Window { get; set; }
}

[Collection("postgresql")]
public sealed class PostgreSqlArrayRangeTests(PostgreSqlFixture fixture)
{
    private static readonly CompiledQuery<ArrayRangeRow, (int[] Labels, NpgsqlRange<int> Window)> Compiled =
        CompiledQuery.For<ArrayRangeRow, (int[] Labels, NpgsqlRange<int> Window)>((q, args) => q.Where(row =>
            SqlFn.Array.Overlaps(row.Labels, args.Labels) && SqlFn.Range.Overlaps(row.Window, args.Window)));

    [Fact]
    public void Array_and_range_operators_render_with_bound_values_and_reject_unsupported_dialects()
    {
        var labels = new[] { 3, 8 };
        var range = new NpgsqlRange<int>(10, true, 20, false);
        Expression<Func<ArrayRangeRow, bool>> predicate = row => SqlFn.Array.ContainsAll(row.Labels, labels)
            && SqlFn.Range.Overlaps(row.Window, range);
        var map = EntityAccessorRegistry.Get<ArrayRangeRow>().ValueOrThrow().Map;
        var dialect = PostgreSqlDataProvider.Instance.Dialect;
        var scope = new TranslationScope(dialect, NamingPolicy.AsIs).Bind(predicate.Parameters[0], map);
        var rendered = SqlWriter.RenderExpression(SqlTranslator.TranslatePredicate(predicate, scope).ValueOrThrow(), dialect);
        Assert.Equal("(\"Labels\" @> @p0) AND (\"Window\" && @p1)", rendered.Text);
        Assert.Equal(labels, Assert.IsType<int[]>(rendered.Parameters[0].BoxedValue));
        Assert.Equal(range, Assert.IsType<NpgsqlRange<int>>(rendered.Parameters[1].BoxedValue));

        var unsupported = new TranslationScope(new UnsupportedDialect(), NamingPolicy.AsIs).Bind(predicate.Parameters[0], map);
        Assert.Equal(CL.Data.Errors.DataErrors.TranslationFailedCode, SqlTranslator.TranslatePredicate(predicate, unsupported).Error!.Code);
    }

    [SkippableFact]
    public async Task Native_array_and_range_filters_and_projections_execute_on_postgresql()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);
        var db = fixture.Db;
        (await db.ExecuteSqlAsync(SqlText.Raw("DROP TABLE IF EXISTS pg_array_range_conf"))).ValueOrThrow();
        try
        {
            (await db.Schema.SyncAsync<ArrayRangeRow>(new CL.Data.Schema.SchemaSyncOptions { Force = true })).ValueOrThrow();
            var repository = db.Repository<ArrayRangeRow>();
            (await repository.InsertManyAsync(new[]
            {
                new ArrayRangeRow { Id = 1, Labels = [1, 3, 3], Names = ["red", null], Window = new NpgsqlRange<int>(10, true, 20, false) },
                new ArrayRangeRow { Id = 2, Labels = [2, 4], Names = ["blue"], Window = new NpgsqlRange<int>(20, true, 30, false) },
                new ArrayRangeRow { Id = 3, Labels = [], Names = [], Window = NpgsqlRange<int>.Empty },
            })).ValueOrThrow();

            var labels = new[] { 3 };
            var window = new NpgsqlRange<int>(15, true, 20, false);
            var point = 20;
            var query = db.Query<ArrayRangeRow>();
            Assert.Equal([1], (await query.Where(row => SqlFn.Array.Contains(row.Labels, 3)).Select(row => row.Id).ToListAsync()).ValueOrThrow());
            Assert.Equal([1], (await query.Where(row => SqlFn.Array.Contains(row.Names, (string?)null)).Select(row => row.Id).ToListAsync()).ValueOrThrow());
            Assert.Equal([1], (await query.Where(row => SqlFn.Array.ContainsAll(row.Labels, labels)).Select(row => row.Id).ToListAsync()).ValueOrThrow());
            Assert.Equal([1], (await query.Where(row => SqlFn.Array.Overlaps(row.Labels, labels)).Select(row => row.Id).ToListAsync()).ValueOrThrow());
            Assert.Equal([2, 3], (await query.Where(row => SqlFn.Array.ContainedBy(row.Labels, new[] { 2, 4 })).OrderBy(row => row.Id).Select(row => row.Id).ToListAsync()).ValueOrThrow());
            Assert.Equal(new int?[] { 3, 2, 0 }, (await query.OrderBy(row => row.Id).Select(row => SqlFn.Array.Length(row.Labels)).ToListAsync()).ValueOrThrow());
            Assert.Equal([2], (await query.Where(row => SqlFn.Range.Contains(row.Window, point)).Select(row => row.Id).ToListAsync()).ValueOrThrow());
            Assert.Equal([1], (await query.Where(row => SqlFn.Range.ContainsRange(row.Window, window)).Select(row => row.Id).ToListAsync()).ValueOrThrow());
            Assert.Equal([1], (await query.Where(row => SqlFn.Range.Overlaps(row.Window, window)).Select(row => row.Id).ToListAsync()).ValueOrThrow());
            Assert.Equal([2], (await query.Where(row => SqlFn.Range.Adjacent(row.Window, window)).Select(row => row.Id).ToListAsync()).ValueOrThrow());
            Assert.Equal([3], (await query.Where(row => SqlFn.Range.IsEmpty(row.Window)).Select(row => row.Id).ToListAsync()).ValueOrThrow());
            Assert.Equal([3], (await query.Where(row => SqlFn.Range.ContainedBy(row.Window, window)).Select(row => row.Id).ToListAsync()).ValueOrThrow());
            Assert.Equal(new int?[] { 10, 20, null }, (await query.OrderBy(row => row.Id).Select(row => PostgresRange.Lower(row.Window)).ToListAsync()).ValueOrThrow());
            Assert.Equal(new int?[] { 20, 30, null }, (await query.OrderBy(row => row.Id).Select(row => PostgresRange.Upper(row.Window)).ToListAsync()).ValueOrThrow());
            // The bound type is inferred, including a captured range that must remain SQL-only.
            Assert.Equal(15, (await query.Where(row => row.Id == 1).Select(row => PostgresRange.Lower(window)).FirstOrDefaultAsync()).ValueOrThrow());

            Assert.Equal(1, Assert.Single((await Compiled.ToListAsync(db, ([3], window))).ValueOrThrow()).Id);
            Assert.Empty((await Compiled.ToListAsync(db, ([4], window))).ValueOrThrow());
            // Rebinding captured values uses a new array parameter, not the first plan's values.
            labels = [4];
            Assert.Equal([2], (await query.Where(row => SqlFn.Array.ContainsAll(row.Labels, labels)).Select(row => row.Id).ToListAsync()).ValueOrThrow());
        }
        finally
        {
            (await db.ExecuteSqlAsync(SqlText.Raw("DROP TABLE IF EXISTS pg_array_range_conf"))).ValueOrThrow();
        }
    }

    private sealed class UnsupportedDialect : SqlDialect;
}
