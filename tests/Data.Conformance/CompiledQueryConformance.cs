using CL.Data.Errors;
using CL.Data.Query;
using CodeLogic.Core.Results;

namespace Data.Conformance;

/// <summary>Compiled queries return what the equivalent regular query returns, for changing arguments.</summary>
public abstract class CompiledQueryConformance(ProviderFixture fixture) : ConformanceSuite(fixture)
{
    private static readonly CompiledQuery<Product, long> ById =
        CompiledQuery.For<Product, long>((q, id) => q.Where(p => p.Id == id));

    private static readonly CompiledQuery<Product, (string? Name, decimal Min)> Search =
        CompiledQuery.For<Product, (string? Name, decimal Min)>((q, a) => q.Where(p => (a.Name == null || p.Name == a.Name) && p.Price >= a.Min).OrderBy(p => p.Sku));

    private static readonly CompiledQuery<Product, long[]> InIds =
        CompiledQuery.For<Product, long[]>((q, ids) => q.Where(p => ids.Contains(p.Id)).OrderBy(p => p.Id));

    private static readonly CompiledQuery<Product, string> SkuPrefix =
        CompiledQuery.For<Product, string>((q, prefix) => q.Where(p => p.Sku.StartsWith(prefix)).Take(2).OrderBy(p => p.Sku));

    private static readonly CompiledQuery<Product, int> BadTake =
        CompiledQuery.For<Product, int>((q, n) => q.Take(n));

    private static readonly CompiledQuery<Product, string> CachedBySku =
        CompiledQuery.For<Product, string>((q, sku) => q.Where(p => p.Sku == sku).WithCache());

    [SkippableFact]
    public async Task Compiled_views_stay_bounded_and_rebind_evicted_tenants()
    {
        RequireProvider();
        var note = (await Db.ForTenant(1).Repository<TenantNote>().InsertAsync(new TenantNote { Text = "first" })).ValueOrThrow();
        var plan = CompiledQuery.For<TenantNote, Guid>((q, id) => q.Where(n => n.Id == id));
        Assert.NotNull((await plan.FirstOrDefaultAsync(Db.ForTenant(1), note.Id)).ValueOrThrow());
        for (var tenant = 2; tenant <= CompiledQuery<TenantNote, Guid>.MaxViewKeys + 1; tenant++)
            Assert.Null((await plan.FirstOrDefaultAsync(Db.ForTenant(tenant), note.Id)).ValueOrThrow());
        Assert.NotNull((await plan.FirstOrDefaultAsync(Db.ForTenant(1), note.Id)).ValueOrThrow());
        Assert.Equal(CompiledQuery<TenantNote, Guid>.MaxViewKeys, plan.CachedViews(Db));
    }

    [SkippableFact]
    public async Task Prepared_lookup_preserves_tenant_scope_and_transaction_visibility()
    {
        RequireProvider();
        using var cache = new CL.Data.Caching.DataCache();
        await using var db = Fixture.CreateDatabase(new CL.Data.Execution.DatabaseOptions { Cache = cache });
        var policy = new CL.Data.Caching.CachePolicy { KeyStrategy = CL.Data.Caching.CacheKeyStrategy.CompiledArguments };
        var first = db.ForTenant(1);
        var second = db.ForTenant(2);
        var note = (await first.Repository<TenantNote>().InsertAsync(new TenantNote { Text = "first" })).ValueOrThrow();
        var plan = CompiledQuery.For<TenantNote, Guid>((q, id) => q.Where(n => n.Id == id).WithCache(policy));
        Assert.NotNull((await plan.FirstOrDefaultAsync(first, note.Id)).ValueOrThrow());
        Assert.Null((await plan.FirstOrDefaultAsync(second, note.Id)).ValueOrThrow());
        await using (var tx = (await first.BeginTransactionAsync()).ValueOrThrow())
        {
            (await tx.Db.ForTenant(1).Repository<TenantNote>().DeleteAsync(note)).ValueOrThrow();
            Assert.Null((await plan.FirstOrDefaultAsync(tx.Db.ForTenant(1), note.Id)).ValueOrThrow());
        }
        Assert.NotNull((await plan.FirstOrDefaultAsync(first, note.Id)).ValueOrThrow());
        Assert.Null((await plan.FirstOrDefaultAsync(second, note.Id)).ValueOrThrow());
    }

    [SkippableFact]
    public async Task Compiled_argument_hits_distinguish_values_and_invalidate_after_writes()
    {
        RequireProvider();
        await SeedAsync();
        using var cache = new CL.Data.Caching.DataCache();
        await using var db = Fixture.CreateDatabase(new CL.Data.Execution.DatabaseOptions { Cache = cache });
        var plans = new List<CompiledQuery<Product, string>>();
        foreach (var algorithm in Enum.GetValues<CL.Data.Caching.CacheHashAlgorithm>().Where(CL.Data.Caching.CacheHashAlgorithms.IsSupported))
        {
            var policy = new CL.Data.Caching.CachePolicy { KeyStrategy = CL.Data.Caching.CacheKeyStrategy.CompiledArguments, HashAlgorithm = algorithm };
            var lookup = CompiledQuery.For<Product, string>((q, sku) => q.Where(p => p.Sku == sku).WithCache(policy));
            plans.Add(lookup);
            Assert.Equal("CQ-3", (await lookup.FirstOrDefaultAsync(db, "CQ-3")).ValueOrThrow()!.Sku);
            Assert.Null((await lookup.FirstOrDefaultAsync(db, "absent")).ValueOrThrow());
            var hits = cache.Hits;
            Assert.Equal("CQ-3", (await lookup.FirstOrDefaultAsync(db, "CQ-3")).ValueOrThrow()!.Sku);
            Assert.Equal(hits + 1, cache.Hits);
        }
        (await db.Query<Product>().Where(p => p.Sku == "CQ-3").DeleteAsync()).ValueOrThrow();
        foreach (var plan in plans) Assert.Null((await plan.FirstOrDefaultAsync(db, "CQ-3")).ValueOrThrow());
    }

    [SkippableFact]
    public async Task Compiled_queries_keep_their_cache_policy()
    {
        RequireProvider();
        await SeedAsync();
        await using var db = Fixture.CreateDatabase(new CL.Data.Execution.DatabaseOptions { Cache = new CL.Data.Caching.DataCache() });
        Assert.Equal(1L, (await CachedBySku.CountAsync(db, "CQ-3")).ValueOrThrow());
        Assert.Equal(30m, (await CachedBySku.FirstOrDefaultAsync(db, "CQ-3")).ValueOrThrow()!.Price);

        // Changed behind the cache's back (no invalidation): the cached results are served.
        (await db.WithConnectionAsync(async (connection, _, token) =>
        {
            await using var command = connection.CreateCommand();
            command.CommandText = $"DELETE FROM {db.Provider.Dialect.QuoteIdentifier("conf_products")} WHERE {db.Provider.Dialect.QuoteIdentifier("Sku")} = 'CQ-3'";
            return await command.ExecuteNonQueryAsync(token);
        })).ValueOrThrow();
        Assert.Equal(1L, (await CachedBySku.CountAsync(db, "CQ-3")).ValueOrThrow());
        Assert.NotNull((await CachedBySku.FirstOrDefaultAsync(db, "CQ-3")).ValueOrThrow());
        Assert.Equal(0L, (await db.Query<Product>().Where(p => p.Sku == "CQ-3").CountAsync()).ValueOrThrow());
    }

    [SkippableFact]
    public async Task Compiled_cache_tracks_correlated_tables_for_every_terminal()
    {
        RequireProvider();
        var products = await SeedAsync();
        await using var db = Fixture.CreateDatabase(new CL.Data.Execution.DatabaseOptions { Cache = new CL.Data.Caching.DataCache() });
        var query = CompiledQuery.For<Product, long>((q, id) =>
            q.Where(p => p.Id == id).WhereExists<ProductTag>((p, t) => p.Id == t.ProductId).WithCache(null));
        var product = products[0];
        Assert.Empty((await query.ToListAsync(db, product.Id)).ValueOrThrow());
        Assert.Null((await query.FirstOrDefaultAsync(db, product.Id)).ValueOrThrow());
        Assert.False((await query.AnyAsync(db, product.Id)).ValueOrThrow());
        Assert.Equal(0L, (await query.CountAsync(db, product.Id)).ValueOrThrow());

        (await db.Repository<ProductTag>().InsertAsync(new ProductTag { ProductId = product.Id, Tag = "related" })).ValueOrThrow();

        Assert.Single((await query.ToListAsync(db, product.Id)).ValueOrThrow());
        Assert.Equal(product.Id, (await query.FirstOrDefaultAsync(db, product.Id)).ValueOrThrow()!.Id);
        Assert.True((await query.AnyAsync(db, product.Id)).ValueOrThrow());
        Assert.Equal(1L, (await query.CountAsync(db, product.Id)).ValueOrThrow());
    }

    [SkippableFact]
    public async Task Compiled_first_replays_fresh_cached_objects_and_empty_results()
    {
        RequireProvider();
        await SeedAsync();
        await using var db = Fixture.CreateDatabase(new CL.Data.Execution.DatabaseOptions { Cache = new CL.Data.Caching.DataCache() });
        var first = (await CachedBySku.FirstOrDefaultAsync(db, "CQ-3")).ValueOrThrow()!;
        first.Name = "caller mutation";
        var second = (await CachedBySku.FirstOrDefaultAsync(db, "CQ-3")).ValueOrThrow()!;
        Assert.NotSame(first, second);
        Assert.Equal("odd", second.Name);
        Assert.Null((await CachedBySku.FirstOrDefaultAsync(db, "missing")).ValueOrThrow());
        Assert.Null((await CachedBySku.FirstOrDefaultAsync(db, "missing")).ValueOrThrow());
    }

    private async Task<List<Product>> SeedAsync()
    {
        var rows = Enumerable.Range(1, 6).Select(i => new Product { Sku = $"CQ-{i}", Name = i % 2 == 0 ? "even" : "odd", Price = i * 10m, Stock = i }).ToList();
        (await Db.Repository<Product>().InsertManyAsync(rows)).ValueOrThrow();
        return rows;
    }

    [SkippableFact]
    public async Task Compiled_queries_match_regular_queries()
    {
        RequireProvider();
        var rows = await SeedAsync();

        foreach (var row in rows)
            Assert.Equal(row.Sku, (await ById.FirstOrDefaultAsync(Db, row.Id)).ValueOrThrow()!.Sku);
        Assert.Null((await ById.FirstOrDefaultAsync(Db, -1)).ValueOrThrow());

        foreach (var (name, min) in new (string?, decimal)[] { ("even", 0m), (null, 30m), ("odd", 20m), (null, 0m), ("none", 0m) })
        {
            var expected = (await Db.Query<Product>().Where(p => (name == null || p.Name == name) && p.Price >= min).OrderBy(p => p.Sku).ToListAsync()).ValueOrThrow();
            var compiled = (await Search.ToListAsync(Db, (name, min))).ValueOrThrow();
            Assert.Equal(expected.Select(p => p.Sku), compiled.Select(p => p.Sku));
            Assert.Equal(expected.FirstOrDefault()?.Sku, (await Search.FirstOrDefaultAsync(Db, (name, min))).ValueOrThrow()?.Sku);
            Assert.Equal(expected.Count, (await Search.CountAsync(Db, (name, min))).ValueOrThrow());
            Assert.Equal(expected.Count > 0, (await Search.AnyAsync(Db, (name, min))).ValueOrThrow());
        }

        foreach (var ids in new long[][] { [rows[0].Id, rows[2].Id], [rows[1].Id], [], [rows[0].Id, rows[1].Id, rows[5].Id] })
            Assert.Equal(ids.Order(), (await InIds.ToListAsync(Db, ids)).ValueOrThrow().Select(p => p.Id));

        Assert.Equal(["CQ-1"], (await SkuPrefix.ToListAsync(Db, "CQ-1")).ValueOrThrow().Select(p => p.Sku));
        Assert.Equal(2, (await SkuPrefix.ToListAsync(Db, "CQ-")).ValueOrThrow().Count);
    }

    private static readonly CompiledQuery<Product, long> LockedById =
        CompiledQuery.For<Product, long>((q, id) => q.Where(p => p.Id == id).ForUpdate());

    [SkippableFact]
    public async Task Compiled_queries_run_on_views_of_the_database()
    {
        RequireProvider();
        var rows = await SeedAsync();

        // Every transaction (and ReadFrom, ForTenant) is a new view of the database; they share the plans of the database itself.
        foreach (var row in rows.Take(3))
        {
            var inTransaction = await Db.InTransactionAsync((tx, ct) => ById.FirstOrDefaultAsync(tx.Db, row.Id, ct));
            Assert.Equal(row.Sku, inTransaction.ValueOrThrow()!.Sku);
        }
        var view = Db.ReadFrom(CL.Data.Routing.ReadPreference.Primary);
        Assert.Equal(rows[3].Sku, (await ById.FirstOrDefaultAsync(view, rows[3].Id)).ValueOrThrow()!.Sku);
        Assert.Equal(rows[4].Sku, (await ById.FirstOrDefaultAsync(Db, rows[4].Id)).ValueOrThrow()!.Sku);

        // A locking read is planned inside a transaction only; that plan is never reused outside one.
        var locked = await Db.InTransactionAsync((tx, ct) => LockedById.FirstOrDefaultAsync(tx.Db, rows[0].Id, ct));
        Assert.Equal(rows[0].Sku, locked.ValueOrThrow()!.Sku);
        var outside = await LockedById.FirstOrDefaultAsync(Db, rows[0].Id);
        Assert.True(outside.IsFailure);
        Assert.Equal(DataErrors.ValidationCode, outside.Error!.Code);
        locked = await Db.InTransactionAsync((tx, ct) => LockedById.FirstOrDefaultAsync(tx.Db, rows[1].Id, ct));
        Assert.Equal(rows[1].Sku, locked.ValueOrThrow()!.Sku);
    }

    [SkippableFact]
    public async Task Standing_filters_apply_and_bad_chains_are_reported()
    {
        RequireProvider();
        var rows = await SeedAsync();
        (await Db.Repository<Product>().DeleteAsync(rows[0])).ValueOrThrow();   // soft delete
        Assert.Null((await ById.FirstOrDefaultAsync(Db, rows[0].Id)).ValueOrThrow());
        Assert.Equal(5, (await Search.CountAsync(Db, (null, 0m))).ValueOrThrow());

        var bad = await BadTake.ToListAsync(Db, 3);
        Assert.True(bad.IsFailure);
        Assert.Equal(DataErrors.UnsupportedCode, bad.Error!.Code);
    }
}
