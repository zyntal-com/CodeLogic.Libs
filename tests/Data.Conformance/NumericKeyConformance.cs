using CL.Data;
using CodeLogic.Core.Results;
using Xunit;

namespace Data.Conformance;

/// <summary>
/// Tables whose columns are all numbers. Generated mapping once returned their keys as the type all columns convert to
/// (an int next to a float as a float), which cannot hold every key: writes reached another row.
/// </summary>
public abstract class NumericKeyConformance(ProviderFixture fixture) : ConformanceSuite(fixture)
{
    private async Task CreateAsync<T>()
    {
        RequireProvider();
        (await Db.Admin.DropTableAsync<T>()).ThrowIfFailure();
        (await Db.Schema.SyncAsync<T>()).ValueOrThrow();
    }

    [SkippableFact]
    public async Task A_key_next_to_a_float_updates_and_deletes_its_own_row()
    {
        await CreateAsync<KeyAndFloat>();
        var rows = Db.Repository<KeyAndFloat>();
        const int neighbour = 16_777_216, id = 16_777_217;   // the same number as a float
        (await rows.InsertManyAsync([new() { Id = neighbour, Value = 1 }, new() { Id = id, Value = 2 }])).ValueOrThrow();

        (await rows.UpdateAsync(new KeyAndFloat { Id = id, Value = 99 })).ValueOrThrow();
        Assert.Equal([(neighbour, 1f), (id, 99f)], (await Db.Query<KeyAndFloat>().OrderBy(r => r.Id).ToListAsync()).ValueOrThrow().Select(r => (r.Id, r.Value)));

        var work = Db.CreateUnitOfWork();
        var tracked = (await work.Query<KeyAndFloat>().ToListAsync()).ValueOrThrow();
        tracked.Single(r => r.Id == id).Value = 100;
        Assert.Equal(1, (await work.SaveChangesAsync()).ValueOrThrow());
        Assert.Equal(1f, (await rows.GetByIdAsync(neighbour)).ValueOrThrow()!.Value);

        Assert.True((await rows.DeleteAsync(new KeyAndFloat { Id = id })).ValueOrThrow());
        Assert.Equal(neighbour, Assert.Single((await rows.GetAllAsync()).ValueOrThrow()).Id);
    }

    [SkippableFact]
    public async Task A_long_key_next_to_a_double_keeps_every_digit()
    {
        await CreateAsync<KeyAndDouble>();
        const long neighbour = 9_007_199_254_740_992, id = neighbour + 1;
        (await Db.Repository<KeyAndDouble>().InsertManyAsync([new() { Id = neighbour, Value = 1 }, new() { Id = id, Value = 2 }])).ValueOrThrow();
        (await Db.Repository<KeyAndDouble>().UpdateAsync(new KeyAndDouble { Id = id, Value = 3 })).ValueOrThrow();
        Assert.Equal([1d, 3d], (await Db.Query<KeyAndDouble>().OrderBy(r => r.Id).ToListAsync()).ValueOrThrow().Select(r => r.Value));
    }
}

[Table(Name = "numeric_key_float")]
public partial class KeyAndFloat
{
    [Column(Primary = true)] public int Id { get; set; }
    public float Value { get; set; }
}

[Table(Name = "numeric_key_double")]
public partial class KeyAndDouble
{
    [Column(Primary = true)] public long Id { get; set; }
    public double Value { get; set; }
}
