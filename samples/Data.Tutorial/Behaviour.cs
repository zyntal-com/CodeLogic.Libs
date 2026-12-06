using CL.Data;
using CL.Data.Configuration;
using CL.Data.Execution;
using CL.Data.Pipeline;
using CL.Data.Query;
using CL.Data.Sqlite;
using CodeLogic.Core.Results;

namespace Tutorial;

#region interceptor
/// <summary>Rejects products with a negative price and counts executed commands.</summary>
sealed class ShopRules : IDataInterceptor
{
    public int Commands;

    public ValueTask<Error?> OnSavingAsync(EntitySaveContext context)
    {
        foreach (var entity in context.Entities)
            if (entity is Product { Price: < 0 })
                return ValueTask.FromResult<Error?>(Error.Validation("shop.negative_price", "A price cannot be negative."));
        return ValueTask.FromResult<Error?>(null);                              // null: go ahead
    }

    public ValueTask OnExecutedAsync(CommandContext context, Error? error)
    {
        Interlocked.Increment(ref Commands);                                   // context.Operation, Table, Elapsed, ...
        return ValueTask.CompletedTask;
    }
}
#endregion

static class BehaviourLesson
{
    public static async Task RunAsync(Database db)
    {
        #region audit
        var customer = (await db.Repository<Customer>().InsertAsync(
            new Customer { Name = "Drew", Email = "drew@example.com" })).ValueOrThrow();
        Console.WriteLine(customer.CreatedBy);                                  // alice: from DatabaseOptions.UserAccessor

        var product = (await db.Query<Product>().FirstOrDefaultAsync(p => p.Sku == "MUG")).ValueOrThrow()!;
        // product.CreatedAt and product.UpdatedAt were stamped (UTC, from DatabaseOptions.Time); every update moves UpdatedAt.
        #endregion
        Check.That(customer.CreatedBy == "alice" && product.CreatedAt != default, "audit");

        #region concurrency
        var products = db.Repository<Product>();
        var mine = (await products.GetByIdAsync(product.Id)).ValueOrThrow()!;
        var theirs = (await products.GetByIdAsync(product.Id)).ValueOrThrow()!;

        theirs.Price = 9.00m;
        (await products.UpdateAsync(theirs)).ValueOrThrow();                    // Version n -> n + 1

        mine.Stock = 0;
        var lost = await products.UpdateAsync(mine);                            // still carries Version n
        if (lost is ConflictError stale)
            Console.WriteLine(stale.Code);                                      // data.concurrency: reload and retry
        #endregion
        Check.That(lost.IsFailure && lost.Error!.Code == "data.concurrency", "concurrency");

        #region tenancy
        var acme = db.ForTenant("acme");                                        // a view: same pools, fixed tenant
        var globex = db.ForTenant("globex");
        (await acme.Repository<Note>().InsertAsync(new Note { Text = "Acme only" })).ValueOrThrow();   // TenantId stamped: acme
        (await globex.Repository<Note>().InsertAsync(new Note { Text = "Globex only" })).ValueOrThrow();

        var acmeNotes = (await acme.Query<Note>().ToListAsync()).ValueOrThrow();   // 1 row: WHERE TenantId = 'acme' is added
        var noTenant = await db.Query<Note>().ToListAsync();                       // data.tenant_missing: no tenant, no rows
        #endregion
        Check.That(acmeNotes.Single().Text == "Acme only" && noTenant.IsFailure && noTenant.Error!.Code == "data.tenant_missing", "tenancy");

        #region filters
        var rules = new ShopRules();
        await using var shop = Database.Create("shop-filtered", SqliteDataProvider.Instance, db.Config, new DatabaseOptions
        {
            Filters = [DataFilter.For<Product>(p => p.Status == ProductStatus.Active)],   // added to every Product query
            Interceptors = [rules],
        }).ValueOrThrow();

        var active = (await shop.Query<Product>().CountAsync()).ValueOrThrow();                  // Active products only
        var everything = (await shop.Query<Product>().IgnoreFilters().CountAsync()).ValueOrThrow();   // the filter lifted
        #endregion
        Check.That(active < everything, "filters");

        #region intercept
        var rejected = await shop.Repository<Product>().InsertAsync(
            new Product { Sku = "BAD", Name = "Bad", CategoryId = product.CategoryId, Price = -1m });
        Console.WriteLine(rejected.Error?.Code);                                // shop.negative_price: nothing was sent
        Console.WriteLine($"{rules.Commands} commands ran through the interceptor");
        #endregion
        Check.That(rejected.Error?.Code == "shop.negative_price" && rules.Commands > 0, "intercept");
    }
}
