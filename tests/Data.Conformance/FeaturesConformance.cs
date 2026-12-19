using CL.Data;
using CL.Data.Errors;
using CL.Data.Query;
using CL.Data.Schema;
using CL.Data.Sql;
using CodeLogic.Core.Results;

namespace Data.Conformance;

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
}
