using CL.Data;
using CL.Data.Schema;
using CL.Data.Sql;
using CodeLogic.Core.Results;

namespace Data.Conformance;

/// <summary>A pet: the base of a table-per-hierarchy mapping declared with attributes.</summary>
[Table(Name = "conf_pets")]
[Discriminator(nameof(Kind))]
[DerivedType<ConfDog>("dog")]
[DerivedType<ConfPuppy>("puppy")]
[DerivedType<ConfCat>("cat")]
public abstract class ConfPet
{
    /// <summary>Identity.</summary>
    [Column(Primary = true, AutoIncrement = true)] public long Id { get; set; }
    /// <summary>Discriminator.</summary>
    [Column(Size = 16)] public string Kind { get; set; } = "";
    /// <summary>Name.</summary>
    [Column(Size = 50)] public string Name { get; set; } = "";
}

/// <summary>A dog; also the base of <see cref="ConfPuppy"/>.</summary>
public class ConfDog : ConfPet
{
    /// <summary>Only dogs have it.</summary>
    public bool Barks { get; set; }
}

/// <summary>A puppy: a dog with an age.</summary>
public sealed class ConfPuppy : ConfDog
{
    /// <summary>Only puppies have it.</summary>
    public int AgeWeeks { get; set; }
}

/// <summary>A cat.</summary>
public sealed class ConfCat : ConfPet
{
    /// <summary>Only cats have it.</summary>
    public int Lives { get; set; }
    /// <summary>Optional.</summary>
    [Column(Size = 30)] public string? Color { get; set; }
}

/// <summary>Shape kinds, stored as numbers.</summary>
public enum ConfShapeKind
{
    /// <summary>A circle.</summary>
    Circle = 1,
    /// <summary>A concrete base row.</summary>
    Plain = 2,
}

/// <summary>A concrete base class with an enum discriminator and rows of its own.</summary>
[Table(Name = "conf_shapes")]
[Discriminator(nameof(Kind))]
[DerivedType<ConfShape>(ConfShapeKind.Plain)]
[DerivedType<ConfCircle>(1)]   // the enum's number works too
public class ConfShape
{
    /// <summary>Identity.</summary>
    [Column(Primary = true, AutoIncrement = true)] public long Id { get; set; }
    /// <summary>Discriminator.</summary>
    public ConfShapeKind Kind { get; set; }
}

/// <summary>A circle.</summary>
public sealed class ConfCircle : ConfShape
{
    /// <summary>Radius.</summary>
    public double Radius { get; set; }
}

/// <summary>Table per hierarchy from attributes: polymorphic reads and writes on one table.</summary>
public abstract class HierarchyConformance(ProviderFixture fixture) : ConformanceSuite(fixture)
{
    private async Task CreateTableAsync()
    {
        (await Db.ExecuteSqlAsync($"DROP TABLE IF EXISTS {Sql.Identifier("conf_pets")}")).ValueOrThrow();
        (await Db.Schema.SyncAsync<ConfPet>(new SchemaSyncOptions { Level = SchemaSyncLevel.Additive, Force = true })).ValueOrThrow();
    }

    private async Task<(ConfDog Dog, ConfPuppy Puppy, ConfCat Cat)> SeedAsync()
    {
        await CreateTableAsync();
        var dog = (await Db.Repository<ConfDog>().InsertAsync(new ConfDog { Name = "rex", Barks = true })).ValueOrThrow();
        var puppy = (await Db.Repository<ConfDog>().InsertAsync(new ConfPuppy { Name = "bit", AgeWeeks = 9 })).ValueOrThrow();
        var cat = (await Db.Repository<ConfPet>().InsertAsync(new ConfCat { Name = "tom", Lives = 9 })).ValueOrThrow();
        return (dog, (ConfPuppy)puppy, (ConfCat)cat);
    }

    [SkippableFact]
    public async Task Base_queries_return_each_row_as_its_own_type()
    {
        RequireProvider();
        var (dog, puppy, cat) = await SeedAsync();
        Assert.Equal("dog", dog.Kind);   // an insert writes the discriminator, and the entity shows it
        Assert.Equal("puppy", puppy.Kind);
        Assert.Equal("cat", cat.Kind);

        var pets = (await Db.Query<ConfPet>().OrderBy(p => p.Id).ToListAsync()).ValueOrThrow();
        Assert.Collection(pets,
            p => Assert.True(Assert.IsType<ConfDog>(p).Barks),
            p => Assert.Equal(9, Assert.IsType<ConfPuppy>(p).AgeWeeks),
            p => Assert.Equal(9, Assert.IsType<ConfCat>(p).Lives));
        Assert.Equal(["rex", "bit", "tom"], pets.Select(p => p.Name));
        Assert.Equal(3L, (await Db.Query<ConfPet>().CountAsync()).ValueOrThrow());
        Assert.Equal("tom", (await Db.Query<ConfPet>().FirstOrDefaultAsync(p => p.Kind == "cat")).ValueOrThrow()!.Name);
    }

    [SkippableFact]
    public async Task Derived_queries_read_their_own_rows_and_those_of_types_derived_from_them()
    {
        RequireProvider();
        await SeedAsync();
        var dogs = (await Db.Query<ConfDog>().OrderBy(d => d.Id).ToListAsync()).ValueOrThrow();
        Assert.Equal([typeof(ConfDog), typeof(ConfPuppy)], dogs.Select(d => d.GetType()));
        Assert.Equal("rex", Assert.Single((await Db.Query<ConfDog>().Where(d => d.Barks).ToListAsync()).ValueOrThrow()).Name);
        Assert.Equal("bit", Assert.Single((await Db.Query<ConfPuppy>().ToListAsync()).ValueOrThrow()).Name);
        Assert.Equal(1L, (await Db.Query<ConfCat>().CountAsync()).ValueOrThrow());
        Assert.Empty((await Db.Query<ConfCat>().Where(c => c.Name == "rex").ToListAsync()).ValueOrThrow());
        // Set-based writes are limited to the type's rows too.
        Assert.Equal(2, (await Db.Query<ConfDog>().AllRows().UpdateAsync(d => new ConfDog { Name = d.Name + "!" })).ValueOrThrow());
        Assert.Equal("tom", (await Db.Query<ConfCat>().FirstOrDefaultAsync()).ValueOrThrow()!.Name);
    }

    [SkippableFact]
    public async Task Updates_and_deletes_go_through_any_repository_of_the_hierarchy()
    {
        RequireProvider();
        var (dog, puppy, cat) = await SeedAsync();
        cat.Lives = 8;
        cat.Color = "grey";
        (await Db.Repository<ConfPet>().UpdateAsync(cat)).ValueOrThrow();
        var read = Assert.IsType<ConfCat>((await Db.Repository<ConfPet>().GetByIdAsync(cat.Id)).ValueOrThrow());
        Assert.Equal((8, "grey"), (read.Lives, read.Color));

        Assert.True((await Db.Repository<ConfDog>().DeleteAsync(puppy)).ValueOrThrow());
        Assert.Equal(["rex", "tom"], (await Db.Query<ConfPet>().OrderBy(p => p.Id).ToListAsync()).ValueOrThrow().Select(p => p.Name));

        // Tracked: a unit of work saves the changed column of whatever type the row is.
        var work = Db.CreateUnitOfWork();
        var tracked = Assert.IsType<ConfDog>((await work.Query<ConfPet>().FirstOrDefaultAsync(p => p.Id == dog.Id)).ValueOrThrow());
        tracked.Barks = false;
        Assert.Equal(1, (await work.SaveChangesAsync()).ValueOrThrow());
        Assert.False((await Db.Query<ConfDog>().FirstOrDefaultAsync(d => d.Id == dog.Id)).ValueOrThrow()!.Barks);
    }

    [SkippableFact]
    public async Task Enum_discriminators_and_a_concrete_base_with_rows_of_its_own()
    {
        RequireProvider();
        (await Db.ExecuteSqlAsync($"DROP TABLE IF EXISTS {Sql.Identifier("conf_shapes")}")).ValueOrThrow();
        (await Db.Schema.SyncAsync<ConfShape>(new SchemaSyncOptions { Level = SchemaSyncLevel.Additive, Force = true })).ValueOrThrow();
        (await Db.Repository<ConfShape>().InsertManyAsync([new ConfShape(), new ConfCircle { Radius = 2.5 }])).ValueOrThrow();
        var shapes = (await Db.Query<ConfShape>().OrderBy(s => s.Id).ToListAsync()).ValueOrThrow();
        Assert.Equal([typeof(ConfShape), typeof(ConfCircle)], shapes.Select(s => s.GetType()));
        Assert.Equal([ConfShapeKind.Plain, ConfShapeKind.Circle], shapes.Select(s => s.Kind));
        Assert.Equal(2.5, Assert.Single((await Db.Query<ConfCircle>().ToListAsync()).ValueOrThrow()).Radius);
    }

    [SkippableFact]
    public async Task The_table_has_every_types_columns_and_only_shared_ones_are_required()
    {
        RequireProvider();
        await CreateTableAsync();
        var table = (await Db.Provider.Introspector!.ReadTableAsync(Db, "conf_pets")).ValueOrThrow()!;
        bool Nullable(string name) => table.Columns.Single(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)).Nullable;
        Assert.False(Nullable("Name"));
        Assert.False(Nullable("Kind"));
        Assert.True(Nullable("Barks"));
        Assert.True(Nullable("AgeWeeks"));
        Assert.True(Nullable("Lives"));
        // Syncing a derived type syncs the whole table.
        var plan = (await Db.Schema.PlanAsync<ConfCat>(SchemaSyncLevel.Full)).ValueOrThrow();
        Assert.Empty(plan.Apply);
        Assert.Empty(plan.Pending);
    }
}
