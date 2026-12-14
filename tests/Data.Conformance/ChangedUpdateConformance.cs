using CL.Data.Execution;
using CL.Data.Pipeline;
using CL.Data.Sql;
using CodeLogic.Core.Results;

namespace Data.Conformance;

/// <summary>Updates that write only changed columns, and send nothing when nothing changed.</summary>
public abstract class ChangedUpdateConformance(ProviderFixture fixture) : ConformanceSuite(fixture)
{
    private sealed class Recorder : IDataInterceptor
    {
        public readonly List<string> Commands = [];

        public ValueTask<CodeLogic.Core.Results.Error?> OnExecutingAsync(CommandContext context)
        {
            lock (Commands) Commands.Add(context.Spec.Sql);
            return ValueTask.FromResult<CodeLogic.Core.Results.Error?>(null);
        }
    }

    private async Task<Product> SeedAsync(Database db) =>
        (await db.Repository<Product>().InsertAsync(new Product { Sku = "CU-1", Name = "before", Price = 10m, Stock = 1 })).ValueOrThrow();

    /// <summary>Checks deferred execution and reference identity across repeated tracked queries.</summary>
    [SkippableFact]
    public async Task Tracking_resolves_keys_and_defers_writes_until_save()
    {
        RequireProvider();
        await SeedAsync(Db);
        var unit = Db.CreateUnitOfWork();
        var row = Assert.Single((await unit.LoadAsync<Product>(q => q.Where(p => p.Stock == 1))).ValueOrThrow());
        Assert.Same(row, Assert.Single((await unit.LoadAsync<Product>(q => q)).ValueOrThrow()));
        row.Stock = 4;
        var added = unit.Add(new Product { Sku = "CU-2", Name = "new" }).ValueOrThrow();
        Assert.Equal(1L, (await Db.Query<Product>().Where(p => p.Stock == 1).CountAsync()).ValueOrThrow());
        Assert.Equal(2, (await unit.SaveChangesAsync()).ValueOrThrow());
        Assert.True(added.Id > 0);
        Assert.Equal(0, (await unit.SaveChangesAsync()).ValueOrThrow());
        unit.Remove(row).ThrowIfFailure();
        Assert.Equal(1, (await unit.SaveChangesAsync()).ValueOrThrow());
        Assert.Equal("CU-2", Assert.Single((await Db.Query<Product>().ToListAsync()).ValueOrThrow()).Sku);
    }

    /// <summary>Checks that rollback restores generated values and leaves a failed batch retryable.</summary>
    [SkippableFact]
    public async Task Failed_tracked_batch_restores_generated_keys_and_can_be_retried()
    {
        RequireProvider();
        var unit = Db.CreateUnitOfWork();
        var first = unit.Add(new Product { Sku = "same", Name = "first" }).ValueOrThrow();
        var second = unit.Add(new Product { Sku = "same", Name = "second" }).ValueOrThrow();
        Assert.True((await unit.SaveChangesAsync()).IsFailure);
        Assert.Equal(0L, first.Id);
        Assert.Equal(0L, (await Db.Query<Product>().CountAsync()).ValueOrThrow());
        second.Sku = "different";
        Assert.Equal(2, (await unit.SaveChangesAsync()).ValueOrThrow());
        Assert.Equal(2L, (await Db.Query<Product>().CountAsync()).ValueOrThrow());
    }

    /// <summary>Checks that a scope on a transaction view joins it under a savepoint instead of failing to begin its own.</summary>
    [SkippableFact]
    public async Task Tracking_scope_joins_the_callers_transaction()
    {
        RequireProvider();
        var tx = (await Db.BeginTransactionAsync()).ValueOrThrow();
        await using (tx)
        {
            var unit = tx.Db.CreateUnitOfWork();
            var kept = unit.Add(new Product { Sku = "TX-1", Name = "kept" }).ValueOrThrow();
            Assert.Equal(1, (await unit.SaveChangesAsync()).ValueOrThrow());
            Assert.True(kept.Id > 0);

            // A failed save rolls back to its savepoint only: the earlier save and the transaction survive.
            var failing = tx.Db.CreateUnitOfWork();
            var duplicate = failing.Add(new Product { Sku = "TX-1", Name = "duplicate" }).ValueOrThrow();
            Assert.True((await failing.SaveChangesAsync()).IsFailure);
            Assert.Equal(0L, duplicate.Id);
            Assert.Equal(1L, (await tx.Query<Product>().CountAsync()).ValueOrThrow());

            (await tx.CommitAsync()).ThrowIfFailure();
        }
        Assert.Equal("TX-1", Assert.Single((await Db.Query<Product>().ToListAsync()).ValueOrThrow()).Sku);

        // Rolling back the caller's transaction discards what the scope saved.
        var discarded = (await Db.BeginTransactionAsync()).ValueOrThrow();
        await using (discarded)
        {
            var unit = discarded.Db.CreateUnitOfWork();
            var provisional = unit.Add(new Product { Sku = "TX-2", Name = "discarded" }).ValueOrThrow();
            Assert.Equal(1, (await unit.SaveChangesAsync()).ValueOrThrow());
            provisional.Stock++;
            Assert.Equal(1, (await unit.SaveChangesAsync()).ValueOrThrow());
            (await discarded.RollbackAsync()).ThrowIfFailure();
            Assert.True((await unit.SaveChangesAsync()).IsFailure);
            Assert.True(unit.Attach(provisional).IsFailure);
        }
        Assert.Equal(1L, (await Db.Query<Product>().CountAsync()).ValueOrThrow());
    }

    /// <summary>Checks insert key propagation and child-before-parent delete ordering.</summary>
    [SkippableFact]
    public async Task Related_entries_propagate_generated_keys_and_delete_children_first()
    {
        RequireProvider();
        var unit = Db.CreateUnitOfWork();
        var tag = unit.Add(new ProductTag { Tag = "linked" }).ValueOrThrow();
        var product = unit.Add(new Product { Sku = "graph", Name = "graph" }).ValueOrThrow();
        var relationship = new CL.Data.Query.CollectionRelationship<Product, ProductTag, long>(
            p => p.Id, t => t.ProductId, (_, _) => { });
        unit.Relate(product, tag, relationship).ThrowIfFailure();
        Assert.Equal(2, (await unit.SaveChangesAsync()).ValueOrThrow());
        Assert.Equal(product.Id, tag.ProductId);
        Assert.Equal(product.Id, Assert.Single((await Db.Query<ProductTag>().ToListAsync()).ValueOrThrow()).ProductId);
        unit.Remove(product).ThrowIfFailure();
        unit.Remove(tag).ThrowIfFailure();
        Assert.Equal(2, (await unit.SaveChangesAsync()).ValueOrThrow());
    }

    [SkippableFact]
    public async Task Only_changed_columns_are_written()
    {
        RequireProvider();
        var recorder = new Recorder();
        await using var db = Fixture.CreateDatabase(new DatabaseOptions { Interceptors = [recorder] });
        var product = await SeedAsync(db);

        // Someone else changes the price (without touching the version); a name-only update must not overwrite it.
        (await db.ExecuteSqlAsync($"UPDATE conf_products SET {Sql.Identifier("Price")} = {99m} WHERE {Sql.Identifier("Id")} = {product.Id}")).ValueOrThrow();
        recorder.Commands.Clear();
        var version = product.Version;

        (await db.Repository<Product>().UpdateAsync(product, p => p.Name = "after")).ValueOrThrow();

        Assert.True(recorder.Commands.Count == 1, string.Join(" || ", recorder.Commands));
        var update = recorder.Commands[0];
        Assert.DoesNotContain("Price", update, StringComparison.Ordinal);
        Assert.DoesNotContain("Stock", update, StringComparison.Ordinal);
        var stored = (await db.Query<Product>().FirstOrDefaultAsync(p => p.Id == product.Id)).ValueOrThrow()!;
        Assert.Equal(("after", 99m), (stored.Name, stored.Price));
        Assert.Equal(version + 1, stored.Version);   // the concurrency token still advances
    }

    [SkippableFact]
    public async Task Nothing_changed_sends_nothing()
    {
        RequireProvider();
        var recorder = new Recorder();
        await using var db = Fixture.CreateDatabase(new DatabaseOptions { Interceptors = [recorder] });
        var product = await SeedAsync(db);
        recorder.Commands.Clear();
        var version = product.Version;

        var result = (await db.Repository<Product>().UpdateAsync(product, p => p.Name = "before")).ValueOrThrow();   // same value
        Assert.Same(product, result);
        Assert.True(recorder.Commands.Count == 0, string.Join(" || ", recorder.Commands));
        Assert.Equal(version, product.Version);
    }

    [SkippableFact]
    public async Task Detached_copies_and_snapshots_update_their_differences()
    {
        RequireProvider();
        var repo = Db.Repository<Product>();
        var product = await SeedAsync(Db);

        var original = (await Db.Query<Product>().FirstOrDefaultAsync(p => p.Id == product.Id)).ValueOrThrow()!;
        var edited = (await Db.Query<Product>().FirstOrDefaultAsync(p => p.Id == product.Id)).ValueOrThrow()!;
        edited.Stock = 42;
        (await repo.UpdateChangedAsync(original, edited)).ValueOrThrow();
        Assert.Equal(42, (await Db.Query<Product>().FirstOrDefaultAsync(p => p.Id == product.Id)).ValueOrThrow()!.Stock);

        var snapshot = repo.Snapshot(edited).ValueOrThrow();
        edited.Status = ProductStatus.Live;   // a converter column (stored as text)
        Assert.Equal([nameof(Product.Status)], snapshot.ChangedProperties(edited, CL.Data.Mapping.EntityAccessorRegistry.Get<Product>().ValueOrThrow().Map));
        (await repo.UpdateAsync(edited, snapshot)).ValueOrThrow();
        Assert.Equal(ProductStatus.Live, (await Db.Query<Product>().FirstOrDefaultAsync(p => p.Id == product.Id)).ValueOrThrow()!.Status);
    }
}
