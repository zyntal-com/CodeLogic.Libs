using CL.Data.Query;
using CodeLogic.Core.Results;

namespace Data.Conformance;

/// <summary>Typed joins.</summary>
public abstract class JoinConformance(ProviderFixture fixture) : ConformanceSuite(fixture)
{
    /// <summary>Immutable value object flattened across two columns of the product table.</summary>
    public record Details(string Name, int Stock);
    /// <summary>Base type mapped to the product table by a fluent discriminator.</summary>
    [CL.Data.FluentMapping]
    public abstract class Item
    {
        /// <summary>Product identifier used for queries and snapshot updates.</summary>
        public long Id { get; set; }
        /// <summary>Stored discriminator selecting the concrete item type.</summary>
        public bool Active { get; set; }
        /// <summary>Nested model value reconstructed from the name and stock columns.</summary>
        public Details Details { get; set; } = new("", 0);
    }
    /// <summary>Concrete item produced when the stored discriminator is true.</summary>
    public sealed class ActiveItem : Item;
    /// <summary>Concrete item produced when the stored discriminator is false.</summary>
    public sealed class InactiveItem : Item;
    internal static readonly Lazy<CollectionRelationship<Product, ProductTag, long>> ProductTags = new(() =>
        CL.Data.Mapping.NavigationMapping.HasMany<Product, ProductTag, long>(p => p.Tags, p => p.Id, t => t.ProductId, (p, tags) => p.Tags = tags));
    private static readonly Lazy<CL.Data.Mapping.EntityMap> ItemMap = new(() =>
        new CL.Data.Mapping.EntityModelBuilder<Item>(new CL.Data.TableAttribute { Name = ConformanceTables.Products }, () => new ActiveItem())
            .Property(x => x.Id, (x, v) => x.Id = v, new() { Primary = true, Name = "Id" })
            .Property(x => x.Active, (x, v) => x.Active = v, new() { Name = "Active" })
            .Property(x => x.Details.Name, (x, v) => x.Details = x.Details with { Name = v }, new() { Name = "Name" })
            .Property(x => x.Details.Stock, (x, v) => x.Details = x.Details with { Stock = v }, new() { Name = "Stock" })
            .Discriminate(x => x.Active, active => active ? new ActiveItem() : new InactiveItem()).Register().ValueOrThrow());

    /// <summary>Checks nested predicates, discriminator materialization and updates from a fluent snapshot.</summary>
    [SkippableFact]
    public async Task Fluent_nested_columns_and_discriminator_share_the_repository_pipeline()
    {
        RequireProvider();
        _ = ItemMap.Value;
        var (a, _, _) = await SeedAsync();
        a.Active = false;
        (await Db.Repository<Product>().UpdateAsync(a)).ValueOrThrow();
        var items = (await Db.Query<Item>().Where(x => x.Details.Stock == 0).OrderBy(x => x.Id).ToListAsync()).ValueOrThrow();
        Assert.Equal(3, items.Count);
        Assert.IsType<InactiveItem>(items[0]);
        Assert.IsType<ActiveItem>(items[1]);
        var snapshot = Db.Repository<Item>().Snapshot(items[0]).ValueOrThrow();
        items[0].Details = new("edited", 3);
        (await Db.Repository<Item>().UpdateAsync(items[0], snapshot)).ValueOrThrow();
        Assert.Equal("edited", (await Db.Repository<Product>().GetByIdAsync(a.Id)).ValueOrThrow()!.Name);
    }

    /// <summary>Checks collection predicates and reference identity across inverse and link-table traversals.</summary>
    [SkippableFact]
    public async Task Navigation_predicates_and_many_to_many_resolve_shared_targets()
    {
        RequireProvider();
        await SeedAsync();
        var productTags = ProductTags.Value;
        var match = await Db.AsQueryable<Product>().Where(p => p.Tags.Any(t => t.Tag == "big")).Select(p => p.Sku).ToDataListAsync();
        Assert.Equal(["A"], match.ValueOrThrow());
        var owners = new Dictionary<ProductTag, Product?>();
        var inverse = new ReferenceRelationship<ProductTag, Product, long>(t => t.ProductId, p => p.Id, (t, p) => owners[t] = p);
        var roots = (await Db.Query<Product>().OrderBy(p => p.Sku).Include(productTags).ThenInclude(inverse).ToListAsync()).ValueOrThrow();
        Assert.Same(roots[0], owners[roots[0].Tags[0]]);
        Assert.Same(owners[roots[0].Tags[0]], owners[roots[0].Tags[1]]);
        var siblings = new Dictionary<ProductTag, IReadOnlyList<Product>>();
        var through = new ManyToManyRelationship<ProductTag, ProductTag, Product, string, long>(
            t => t.Tag, t => t.Tag, t => t.ProductId, p => p.Id, (t, products) => siblings[t] = products);
        var red = (await Db.Query<ProductTag>().Where(t => t.Tag == "red").Include(through).ToListAsync()).ValueOrThrow();
        Assert.Equal(2, red.Count);
        Assert.Equal(["A","B"], siblings[red[0]].Select(p => p.Sku).Order());
        Assert.Same(siblings[red[0]][0], siblings[red[1]][0]);
    }

    /// <summary>Checks that a registered child collection receives its newly inserted parent's key.</summary>
    [SkippableFact]
    public async Task AddGraph_discovers_registered_children_and_propagates_generated_keys()
    {
        RequireProvider();
        _ = ProductTags.Value;
        var unit = Db.CreateUnitOfWork();
        var product = new Product { Name = "new", Sku = "graph", Tags = [new ProductTag { Tag = "fresh" }] };
        unit.AddGraph(product).ValueOrThrow();
        Assert.True(unit.AddGraph(product).IsFailure);
        Assert.Equal(2, (await unit.SaveChangesAsync()).ValueOrThrow());
        Assert.Equal(product.Id, Assert.Single((await Db.Query<ProductTag>().ToListAsync()).ValueOrThrow()).ProductId);
    }

    /// <summary>Base type for results assembled from concrete or joined tables.</summary>
    public abstract class Summary
    {
        /// <summary>Name read from the mapped product row.</summary>
        public string Name { get; set; } = "";
    }
    /// <summary>Joined result combining a product and its tag detail.</summary>
    public sealed class TagSummary : Summary
    {
        /// <summary>Key shared by the product and its tag row.</summary>
        public long Id { get; set; }
        /// <summary>Tag from the joined detail row.</summary>
        public string Tag { get; set; } = "";
        /// <summary>Concurrency token retained across joined-row updates.</summary>
        public int Version { get; set; }
    }

    /// <summary>Checks runtime-type write dispatch and transactional persistence of joined base and detail rows.</summary>
    [SkippableFact]
    public async Task Polymorphic_writes_dispatch_concrete_types_and_save_both_joined_rows()
    {
        RequireProvider();
        var hierarchy = new EntityHierarchy<Summary>().Joined<Product, ProductTag, long, TagSummary>(
            p => p.Id, t => t.ProductId,
            (p, t) => new TagSummary { Id = p.Id, Name = p.Name, Tag = t.Tag, Version = p.Version },
            row => new Product { Id = row.Id, Name = row.Name, Sku = "hierarchy", Version = row.Version },
            row => new ProductTag { Tag = row.Tag }, (tag, id) => tag.ProductId = id);
        var saved = Assert.IsType<TagSummary>((await hierarchy.InsertAsync(Db, new TagSummary { Name = "one", Tag = "detail" })).ValueOrThrow());
        Assert.True(saved.Id > 0);
        saved.Name = "changed";
        var edited = (await hierarchy.UpdateAsync(Db, saved)).ValueOrThrow();
        Assert.Equal("changed", Assert.Single((await hierarchy.ToListAsync(Db)).ValueOrThrow()).Name);
        (await hierarchy.DeleteAsync(Db, edited)).ValueOrThrow();
        Assert.Empty((await Db.Query<ProductTag>().ToListAsync()).ValueOrThrow());
        var concrete = new EntityHierarchy<object>().Concrete<Product>();
        var row = (await concrete.InsertAsync(Db, new Product { Name = "two", Sku = "concrete" })).ValueOrThrow();
        Assert.IsType<Product>(row);
        (await concrete.DeleteAsync(Db, row)).ValueOrThrow();
    }

    /// <summary>Checks base-type enumeration across joined and concrete table mappings.</summary>
    [SkippableFact]
    public async Task Hierarchy_reads_joined_and_concrete_mappings()
    {
        RequireProvider();
        await SeedAsync();
        var hierarchy = new EntityHierarchy<Summary>().Joined<Product, ProductTag, long, TagSummary>(
            p => p.Id, t => t.ProductId, (p, t) => new TagSummary { Name = t.Tag });
        Assert.Equal(["big","red","red"], (await hierarchy.ToListAsync(Db)).ValueOrThrow().Select(row => row.Name).Order());
        var concrete = new EntityHierarchy<object>().Concrete<Product>().Concrete<ProductTag>();
        var rows = (await concrete.ToListAsync(Db)).ValueOrThrow();
        Assert.Equal(3, rows.OfType<Product>().Count());
        Assert.Equal(3, rows.OfType<ProductTag>().Count());
    }

    /// <summary>Checks operator order across paged queries and the error for an unsupported LINQ shape.</summary>
    [SkippableFact]
    public async Task Queryable_pages_before_a_join_or_filter_and_rejects_unsupported_operators()
    {
        RequireProvider();
        await SeedAsync();
        var first = Db.AsQueryable<Product>().OrderBy(p => p.Sku).Take(1);
        var rows = await first.Join(Db.AsQueryable<ProductTag>(), p => p.Id, t => t.ProductId,
            (p, t) => new { p.Sku, t.Tag }).ToDataListAsync();
        Assert.Equal(["big","red"], rows.ValueOrThrow().Select(r => r.Tag).Order());
        Assert.Empty((await first.Where(p => p.Sku == "B").ToDataListAsync()).ValueOrThrow());
        var all = Db.AsQueryable<Product>();
        var union = first.Union(all.Where(p => p.Price < 3)).OrderBy(p => p.Sku).Select(p => p.Sku);
        Assert.Equal(["A", "B"], (await union.ToDataListAsync()).ValueOrThrow());
        var tags = Db.AsQueryable<ProductTag>().Where(t => t.Tag == "big");
        var hasBigTag = all.Where(p => tags.Any(t => t.ProductId == p.Id)).Select(p => p.Sku);
        Assert.Equal(["A"], (await hasBigTag.ToDataListAsync()).ValueOrThrow());
        Assert.Equal(CL.Data.Errors.DataErrors.TranslationFailedCode, (await first.Reverse().ToDataListAsync()).Error!.Code);
    }

    /// <summary>Checks that a LINQ join keeps the outer order, then the inner order, as LINQ to Objects does.</summary>
    [SkippableFact]
    public async Task Queryable_join_keeps_both_sides_ordering()
    {
        RequireProvider();
        await SeedAsync();
        var rows = await Db.AsQueryable<Product>().OrderByDescending(p => p.Sku)
            .Join(Db.AsQueryable<ProductTag>().OrderBy(t => t.Tag), p => p.Id, t => t.ProductId, (p, t) => new { p.Sku, t.Tag })
            .ToDataListAsync();
        Assert.Equal(["B:red", "A:big", "A:red"], rows.ValueOrThrow().Select(r => $"{r.Sku}:{r.Tag}"));
    }

    /// <summary>Checks that a captured delegate in a navigation predicate is a translation error, not an exception.</summary>
    [SkippableFact]
    public async Task Navigation_predicate_from_a_delegate_variable_is_a_translation_error()
    {
        RequireProvider();
        _ = ProductTags.Value;
        Func<ProductTag, bool> big = t => t.Tag == "big";
        var result = await Db.AsQueryable<Product>().Where(p => p.Tags.Any(big)).ToDataListAsync();
        Assert.Equal(CL.Data.Errors.DataErrors.TranslationFailedCode, result.Error!.Code);
    }

    /// <summary>Checks that root paging precedes collection loading and all matching children are assigned.</summary>
    [SkippableFact]
    public async Task Include_pages_parents_before_loading_their_collections()
    {
        RequireProvider();
        await SeedAsync();
        var collections = new Dictionary<long, IReadOnlyList<ProductTag>>();
        var tags = new CL.Data.Query.CollectionRelationship<Product, ProductTag, long>(
            p => p.Id, t => t.ProductId, (p, items) => collections.Add(p.Id, items));
        var roots = (await Db.Query<Product>().OrderBy(p => p.Sku).Take(2).Include(tags).ToListAsync()).ValueOrThrow();
        Assert.Equal(["A", "B"], roots.Select(p => p.Sku));
        Assert.Equal(["big", "red"], collections[roots[0].Id].Select(t => t.Tag).Order());
        Assert.Equal("red", Assert.Single(collections[roots[1].Id]).Tag);
    }

    private async Task<(Product A, Product B, Product C)> SeedAsync()
    {
        var a = new Product { Sku = "A", Name = "alpha", Price = 1m };
        var b = new Product { Sku = "B", Name = "bravo", Price = 2m };
        var c = new Product { Sku = "C", Name = "charlie", Price = 3m };
        (await Db.Repository<Product>().InsertManyAsync([a, b, c])).ValueOrThrow();
        (await Db.Repository<ProductTag>().InsertManyAsync([
            new ProductTag { ProductId = a.Id, Tag = "red", Weight = 1 },
            new ProductTag { ProductId = a.Id, Tag = "big", Weight = 2 },
            new ProductTag { ProductId = b.Id, Tag = "red", Weight = 3 },
        ])).ValueOrThrow();
        return (a, b, c);
    }

    [SkippableFact]
    public async Task Inner_join_with_projection_and_conditions_on_both_sides()
    {
        RequireProvider();
        await SeedAsync();
        var rows = (await Db.Query<Product>().Where(p => p.Price < 3m)
            .Join<ProductTag>((p, t) => t.ProductId == p.Id)
            .Where((p, t) => t.Tag == "red")
            .OrderBy((p, t) => p.Sku)
            .Select((p, t) => new { p.Sku, t.Tag, Score = p.Price * t.Weight })
            .ToListAsync()).ValueOrThrow();

        Assert.Equal([("A", "red", 1m), ("B", "red", 6m)], rows.Select(r => (r.Sku, r.Tag, r.Score)));
    }

    /// <summary>Eight tables: every lambda binds its own alias, inner and left joins mix, and both the tuple and the
    /// projected result shapes come back (the tuple past seven elements nests on the C# side only).</summary>
    [SkippableFact]
    public async Task Eight_table_join_binds_every_alias_and_returns_tuples_and_projections()
    {
        RequireProvider();
        await SeedAsync();
        var query = Db.Query<Product>()
            .Join<Product>((p1, p2) => p2.Id == p1.Id)
            .Join<Product>((p1, p2, p3) => p3.Id == p2.Id)
            .Join<Product>((p1, p2, p3, p4) => p4.Id == p3.Id)
            .LeftJoin<ProductTag>((p1, p2, p3, p4, t5) => t5.ProductId == p4.Id && t5.Tag == "red")
            .Join<Product>((p1, p2, p3, p4, t5, p6) => p6.Id == p1.Id)
            .Join<Product>((p1, p2, p3, p4, t5, p6, p7) => p7.Id == p6.Id)
            .LeftJoin<ProductTag>((p1, p2, p3, p4, t5, p6, p7, t8) => t8.ProductId == p7.Id && t8.Tag == "big")
            .Where((p1, p2, p3, p4, t5, p6, p7, t8) => p7.Price < 3m)
            .OrderBy((p1, p2, p3, p4, t5, p6, p7, t8) => p1.Sku);

        var tuples = (await query.ToListAsync()).ValueOrThrow();
        Assert.Equal(["A", "B"], tuples.Select(r => r.Item1.Sku));
        Assert.All(tuples, r => Assert.Equal(r.Item1.Id, r.Item7!.Id));
        Assert.Equal("big", tuples[0].Item8!.Tag);
        Assert.Null(tuples[1].Item8);

        var rows = (await query.Select((p1, p2, p3, p4, t5, p6, p7, t8) => new
        {
            p1.Sku,
            Red = t5 != null,
            Big = t8 != null,
            Weight = t8 == null ? 0 : t8.Weight,
        }).ToListAsync()).ValueOrThrow();
        Assert.Equal([("A", true, true, 2), ("B", true, false, 0)], rows.Select(r => (r.Sku, r.Red, r.Big, r.Weight)));
        Assert.Equal(2L, (await query.CountAsync()).ValueOrThrow());
        Assert.Single((await query.Skip(1).ToListAsync()).ValueOrThrow());
    }

    [SkippableFact]
    public async Task Left_join_returns_null_for_missing_rows()
    {
        RequireProvider();
        await SeedAsync();
        var rows = (await Db.Query<Product>()
            .LeftJoin<ProductTag>((p, t) => t.ProductId == p.Id && t.Tag == "big")
            .OrderBy((p, t) => p.Sku)
            .ToListAsync()).ValueOrThrow();

        Assert.Equal(3, rows.Count);
        Assert.Equal("big", rows[0].Item2!.Tag);
        Assert.Null(rows[1].Item2);
        Assert.Null(rows[2].Item2);
        Assert.Equal(3L, (await Db.Query<Product>().LeftJoin<ProductTag>((p, t) => t.ProductId == p.Id && t.Tag == "big").CountAsync()).ValueOrThrow());

        // Comparing the optional row with null tests its key: rows without (or with) a match.
        var unmatched = (await Db.Query<Product>()
            .LeftJoin<ProductTag>((p, t) => t.ProductId == p.Id && t.Tag == "big")
            .Where((p, t) => t == null)
            .OrderBy((p, t) => p.Sku)
            .Select((p, t) => p.Sku)
            .ToListAsync()).ValueOrThrow();
        Assert.Equal(2, unmatched.Count);
        var matched = (await Db.Query<Product>()
            .LeftJoin<ProductTag>((p, t) => t.ProductId == p.Id && t.Tag == "big")
            .Where((p, t) => t != null)
            .CountAsync()).ValueOrThrow();
        Assert.Equal(1L, matched);
    }

    [SkippableFact]
    public async Task Three_tables_with_a_self_join()
    {
        RequireProvider();
        await SeedAsync();
        var pairs = (await Db.Query<Product>()
            .Join<ProductTag>((p, t1) => t1.ProductId == p.Id)
            .Join<ProductTag>((p, t1, t2) => t2.ProductId == p.Id && t2.Tag != t1.Tag)
            .OrderBy((p, t1, t2) => t1.Tag)
            .Select((p, t1, t2) => new { p.Sku, First = t1.Tag, Second = t2.Tag })
            .ToListAsync()).ValueOrThrow();

        Assert.Equal([("A", "big", "red"), ("A", "red", "big")], pairs.Select(x => (x.Sku, x.First, x.Second)));
    }

    [SkippableFact]
    public async Task Key_selector_joins_and_paging()
    {
        RequireProvider();
        await SeedAsync();
        var q = Db.Query<Product>().Join<ProductTag, long>(p => p.Id, t => t.ProductId).OrderBy((p, t) => t.Weight);
        Assert.Equal(3L, (await q.CountAsync()).ValueOrThrow());
        var page = (await q.Skip(1).Take(1).ToListAsync()).ValueOrThrow();
        Assert.Equal(("A", "big"), (page[0].Item1.Sku, page[0].Item2!.Tag));
    }

    [SkippableFact]
    public async Task Soft_deleted_rows_are_filtered_on_both_sides()
    {
        RequireProvider();
        var (a, _, _) = await SeedAsync();
        await Db.Repository<Product>().DeleteAsync(a);
        var rows = (await Db.Query<ProductTag>().Join<Product>((t, p) => p.Id == t.ProductId).Select((t, p) => p.Sku).ToListAsync()).ValueOrThrow();
        Assert.Equal(["B"], rows);
    }
}
