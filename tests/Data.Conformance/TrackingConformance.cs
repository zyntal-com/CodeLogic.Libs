using CL.Data;
using CL.Data.Mapping;
using CL.Data.Query;
using CodeLogic.Core.Results;

namespace Data.Conformance;

/// <summary>The product table seen with a lazily loaded tag list.</summary>
[Table(Name = ConformanceTables.Products)]
public sealed class LazyProduct
{
    /// <summary>Identity.</summary>
    [Column(Primary = true, AutoIncrement = true)] public long Id { get; set; }
    /// <summary>Unique SKU.</summary>
    [Column(Size = 64)] public string Sku { get; set; } = "";
    /// <summary>Name.</summary>
    [Column(Size = 200)] public string Name { get; set; } = "";
    /// <summary>Tags, loaded on first use (settable on purpose: mappers must still skip it).</summary>
    public LazyList<LazyTag> Tags { get; set; } = new();
}

/// <summary>The tag table seen with a lazily loaded product reference.</summary>
[Table(Name = ConformanceTables.Tags)]
public sealed class LazyTag
{
    /// <summary>Product.</summary>
    [Column(Primary = true, KeyOrder = 1)] public long ProductId { get; set; }
    /// <summary>Tag.</summary>
    [Column(Primary = true, KeyOrder = 2, Size = 32)] public string Tag { get; set; } = "";
    /// <summary>Weight.</summary>
    public int Weight { get; set; }
    /// <summary>The product, loaded on first use.</summary>
    public LazyRef<LazyProduct> Product { get; } = new();
}

/// <summary>Automatic change tracking: queries from a unit of work return tracked instances that a save writes back.</summary>
public abstract class TrackingConformance(ProviderFixture fixture) : ConformanceSuite(fixture)
{
    private static CollectionRelationship<Product, ProductTag, long> Tags => JoinConformance.ProductTags.Value;

    private static readonly Lazy<(CollectionRelationship<LazyProduct, LazyTag, long> Tags, ReferenceRelationship<LazyTag, LazyProduct, long> Product)> LazyNavigations =
        new(() => (NavigationMapping.HasMany<LazyProduct, LazyTag, long>(p => p.Tags, p => p.Id, t => t.ProductId),
            NavigationMapping.HasOne<LazyTag, LazyProduct, long>(t => t.Product, t => t.ProductId, p => p.Id)));

    private sealed class Recorder : CL.Data.Pipeline.IDataInterceptor
    {
        private int _count;
        public int Count => Volatile.Read(ref _count);

        public ValueTask<Error?> OnExecutingAsync(CL.Data.Pipeline.CommandContext context)
        {
            Interlocked.Increment(ref _count);
            return ValueTask.FromResult<Error?>(null);
        }
    }

    private async Task<(Product A, Product B)> SeedAsync()
    {
        var a = new Product { Sku = "TR-A", Name = "alpha", Price = 1m };
        var b = new Product { Sku = "TR-B", Name = "bravo", Price = 2m };
        (await Db.Repository<Product>().InsertManyAsync([a, b])).ValueOrThrow();
        (await Db.Repository<ProductTag>().InsertManyAsync([
            new ProductTag { ProductId = a.Id, Tag = "red", Weight = 1 },
            new ProductTag { ProductId = a.Id, Tag = "big", Weight = 2 },
            new ProductTag { ProductId = b.Id, Tag = "red", Weight = 3 },
        ])).ValueOrThrow();
        return (a, b);
    }

    private async Task<string[]> TagsOfAsync(long productId) =>
        (await Db.Query<ProductTag>().Where(t => t.ProductId == productId).OrderBy(t => t.Tag).ToListAsync()).ValueOrThrow()
            .Select(t => t.Tag).ToArray();

    [SkippableFact]
    public async Task Edits_to_queried_entities_are_saved_without_attach()
    {
        RequireProvider();
        var (a, b) = await SeedAsync();
        var work = Db.CreateUnitOfWork();
        var query = work.Query<Product>().OrderBy(p => p.Sku);
        Assert.True(query.IsTracking);
        var rows = (await query.ToListAsync()).ValueOrThrow();
        Assert.False(work.HasChanges);

        rows[0].Name = "edited";
        Assert.True(work.HasChanges);
        // Reading the row again returns the tracked instance with its unsaved edit.
        Assert.Same(rows[0], (await work.Query<Product>().FirstOrDefaultAsync(p => p.Id == a.Id)).ValueOrThrow());
        Assert.Equal("edited", rows[0].Name);
        // A detached read is a separate object with the stored values, and is not saved.
        var detached = (await work.Query<Product>().AsNoTracking().FirstOrDefaultAsync(p => p.Id == b.Id)).ValueOrThrow()!;
        Assert.NotSame(rows[1], detached);
        detached.Name = "ignored";

        Assert.Equal(1, (await work.SaveChangesAsync()).ValueOrThrow());
        Assert.False(work.HasChanges);
        Assert.Equal("edited", (await Db.Repository<Product>().GetByIdAsync(a.Id)).ValueOrThrow()!.Name);
        Assert.Equal("bravo", (await Db.Repository<Product>().GetByIdAsync(b.Id)).ValueOrThrow()!.Name);
        Assert.Equal(0, (await work.SaveChangesAsync()).ValueOrThrow());
    }

    [SkippableFact]
    public async Task Joins_pages_streams_and_singles_resolve_to_the_tracked_instance()
    {
        RequireProvider();
        var (a, _) = await SeedAsync();
        var work = Db.CreateUnitOfWork();
        var first = (await work.Query<Product>().SingleAsync(p => p.Id == a.Id)).ValueOrThrow();

        var joined = (await work.Query<Product>().Join<ProductTag>((p, t) => t.ProductId == p.Id)
            .Where((p, t) => p.Id == a.Id).ToListAsync()).ValueOrThrow();
        Assert.Equal(2, joined.Count);
        Assert.All(joined, row => Assert.Same(first, row.Item1));

        var page = (await work.Query<Product>().OrderBy(p => p.Sku).ToCursorPageAsync(1)).ValueOrThrow();
        Assert.Same(first, Assert.Single(page.Items));
        await foreach (var streamed in work.Query<Product>().Where(p => p.Id == a.Id).AsAsyncEnumerable())
            Assert.Same(first, streamed);

        joined[0].Item2!.Weight = 9;   // a joined entity is tracked too
        Assert.Equal(1, (await work.SaveChangesAsync()).ValueOrThrow());
        Assert.Contains(9, (await Db.Query<ProductTag>().ToListAsync()).ValueOrThrow().Select(t => t.Weight));
    }

    [SkippableFact]
    public async Task Included_collections_insert_new_children_and_delete_removed_ones()
    {
        RequireProvider();
        var (a, b) = await SeedAsync();
        var work = Db.CreateUnitOfWork();
        var product = Assert.Single((await work.Query<Product>().Where(p => p.Id == a.Id).Include(Tags).ToListAsync()).ValueOrThrow());
        Assert.Equal(2, product.Tags.Count);

        product.Tags = [.. product.Tags.Where(t => t.Tag != "big"), new ProductTag { Tag = "new", Weight = 5 }];
        Assert.True(work.HasChanges);
        Assert.Equal(2, (await work.SaveChangesAsync()).ValueOrThrow());   // one insert, one delete
        Assert.Equal(["new", "red"], await TagsOfAsync(a.Id));
        Assert.Equal(["red"], await TagsOfAsync(b.Id));
        Assert.Equal(a.Id, product.Tags.Single(t => t.Tag == "new").ProductId);

        // The saved contents are the new baseline: nothing more to write.
        Assert.False(work.HasChanges);
        Assert.Equal(0, (await work.SaveChangesAsync()).ValueOrThrow());
    }

    [SkippableFact]
    public async Task Kept_orphans_stay_and_a_removed_parent_takes_its_children_along()
    {
        RequireProvider();
        var (a, b) = await SeedAsync();
        var work = Db.CreateUnitOfWork();
        var kept = Assert.Single((await work.Query<Product>().Where(p => p.Id == a.Id).Include(Tags.OnOrphan(OrphanAction.Keep)).ToListAsync())
            .ValueOrThrow());
        kept.Tags = [];
        Assert.Equal(0, (await work.SaveChangesAsync()).ValueOrThrow());
        Assert.Equal(["big", "red"], await TagsOfAsync(a.Id));

        var parent = Assert.Single((await work.Query<Product>().Where(p => p.Id == b.Id).Include(Tags).ToListAsync()).ValueOrThrow());
        work.Remove(parent).ThrowIfFailure();
        Assert.Equal(2, (await work.SaveChangesAsync()).ValueOrThrow());
        Assert.Empty(await TagsOfAsync(b.Id));
        Assert.Null((await Db.Repository<Product>().GetByIdAsync(b.Id)).ValueOrThrow());
    }

    [SkippableFact]
    public async Task Lazy_collections_load_once_for_every_tracked_parent_and_save_their_changes()
    {
        RequireProvider();
        _ = LazyNavigations.Value;
        var (a, b) = await SeedAsync();
        var recorder = new Recorder();
        await using var db = Fixture.CreateDatabase(new CL.Data.Execution.DatabaseOptions { Interceptors = [recorder] });
        var work = db.CreateUnitOfWork();
        var products = (await work.Query<LazyProduct>().OrderBy(p => p.Sku).ToListAsync()).ValueOrThrow();
        Assert.All(products, p => Assert.False(p.Tags.IsLoaded));
        Assert.Throws<InvalidOperationException>(() => products[0].Tags.Count);   // Async mode: load first

        var before = recorder.Count;
        (await products[0].Tags.LoadAsync()).ThrowIfFailure();
        Assert.Equal(1, recorder.Count - before);   // both products' tags came in one query
        Assert.True(products[1].Tags.IsLoaded);
        Assert.Equal(["big", "red"], products[0].Tags.Select(t => t.Tag).Order());
        Assert.Equal(["red"], products[1].Tags.Select(t => t.Tag));

        // The children are tracked: their reference resolves to the tracked parent without a query.
        var tag = products[0].Tags[0];
        Assert.Same(products[0], (await tag.Product.GetAsync()).ValueOrThrow());

        products[0].Tags.RemoveAll(t => t.Tag == "big");
        products[0].Tags.Add(new LazyTag { Tag = "lazy", Weight = 7 });
        Assert.Equal(2, (await work.SaveChangesAsync()).ValueOrThrow());
        Assert.Equal(["lazy", "red"], await TagsOfAsync(a.Id));
        Assert.Equal(["red"], await TagsOfAsync(b.Id));
    }

    [SkippableFact]
    public async Task Blocking_mode_loads_on_read_and_untracked_reads_stay_plain()
    {
        RequireProvider();
        _ = LazyNavigations.Value;
        var (a, _) = await SeedAsync();
        var work = Db.CreateUnitOfWork();
        work.LazyLoading = LazyLoadMode.Blocking;
        var tag = (await work.Query<LazyTag>().FirstOrDefaultAsync(t => t.ProductId == a.Id && t.Tag == "red")).ValueOrThrow()!;
        Assert.Equal("alpha", tag.Product.Value!.Name);
        Assert.Equal(2, tag.Product.Value.Tags.Count);
        Assert.Contains(tag, tag.Product.Value.Tags);   // one instance per key across both directions

        var plain = (await Db.Query<LazyProduct>().FirstOrDefaultAsync(p => p.Id == a.Id)).ValueOrThrow()!;
        Assert.True(plain.Tags.IsLoaded);
        Assert.Empty(plain.Tags);
        Assert.True((await plain.Tags.LoadAsync()).IsSuccess);   // nothing to load: it is not bound

        var included = Assert.Single((await Db.Query<LazyProduct>().Where(p => p.Id == a.Id).Include(LazyNavigations.Value.Tags).ToListAsync()).ValueOrThrow());
        Assert.Equal(2, included.Tags.Count);
    }

    [SkippableFact]
    public async Task Detection_is_undone_when_the_list_changes_back_before_the_next_save()
    {
        RequireProvider();
        var (a, _) = await SeedAsync();
        var work = Db.CreateUnitOfWork();
        var product = Assert.Single((await work.Query<Product>().Where(p => p.Id == a.Id).Include(Tags).ToListAsync()).ValueOrThrow());
        var original = product.Tags;
        product.Tags = [new ProductTag { Tag = "dup", Weight = 1 }, new ProductTag { Tag = "dup", Weight = 2 }];
        Assert.True((await work.SaveChangesAsync()).IsFailure);   // duplicate key: nothing is stored

        product.Tags = original;
        Assert.False(work.HasChanges);
        Assert.Equal(0, (await work.SaveChangesAsync()).ValueOrThrow());
        Assert.Equal(["big", "red"], await TagsOfAsync(a.Id));
    }
}
