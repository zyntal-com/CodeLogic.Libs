using CL.Data.Execution;
using CodeLogic.Core.Results;

namespace Tutorial;

static class TransactionsLesson
{
    public static async Task RunAsync(Database db)
    {
        var avery = (await db.Query<Customer>().FirstOrDefaultAsync(c => c.Name == "Avery")).ValueOrThrow()!;
        var pen = (await db.Query<Product>().FirstOrDefaultAsync(p => p.Sku == "PEN")).ValueOrThrow()!;

        #region in-transaction
        // Commits when the block returns success; rolls back on an error result or an exception.
        // A deadlock or lock timeout retries the whole block (maxAttempts, 3 by default).
        var placed = await db.InTransactionAsync<Order>(async (tx, ct) =>
        {
            var order = await tx.Repository<Order>().InsertAsync(
                new Order { CustomerId = avery.Id, PlacedAt = DateTimeOffset.UtcNow, Total = 3.00m }, ct);
            if (order is Error e) return e;                                      // returning an error rolls back

            var line = await tx.Repository<OrderLine>().InsertAsync(
                new OrderLine { OrderId = order.Value!.Id, ProductId = pen.Id, Quantity = 2, UnitPrice = 1.50m }, ct);
            if (line is Error lineError) return lineError;

            if (await tx.Repository<Product>().DecrementAsync(pen.Id, p => p.Stock, 2, ct) is Error stockError) return stockError;
            return order.Value;
        });
        var orderId = placed.ValueOrThrow().Id;
        #endregion
        Check.That(orderId > 0, "in-transaction");

        #region rollback
        var failed = await db.InTransactionAsync(async (tx, ct) =>
        {
            await tx.Repository<Order>().InsertAsync(new Order { CustomerId = avery.Id, PlacedAt = DateTimeOffset.UtcNow }, ct);
            return Error.Validation("shop.out_of_stock", "Not enough stock.");  // the insert above is rolled back
        });
        Console.WriteLine(failed.Error?.Code);                                  // shop.out_of_stock
        #endregion
        var orders = (await db.Query<Order>().Where(o => o.Total == 0m).CountAsync()).ValueOrThrow();
        Check.That(failed.IsFailure && orders == 0, "rollback");

        #region explicit
        var tx = (await db.BeginTransactionAsync()).ValueOrThrow();
        await using (tx)
        {
            var locked = (await tx.Query<Product>()
                .Where(p => p.Id == pen.Id)
                .ForUpdate()                                                     // lock the row until commit
                .FirstOrDefaultAsync()).ValueOrThrow()!;
            locked.Stock += 10;
            (await tx.Repository<Product>().UpdateAsync(locked)).ValueOrThrow();

            (await tx.SavepointAsync("before_mug")).ThrowIfFailure();
            await tx.Repository<Product>().IncrementAsync(pen.Id, p => p.Stock, 1000);
            (await tx.RollbackToSavepointAsync("before_mug")).ThrowIfFailure();  // undo only the increment

            (await tx.CommitAsync()).ThrowIfFailure();                           // disposing without commit rolls back
        }
        #endregion
        var penNow = (await db.Repository<Product>().GetByIdAsync(pen.Id)).ValueOrThrow()!;
        Check.That(penNow.Stock == pen.Stock - 2 + 10, "explicit");

        #region lock
        // A named advisory lock across processes: GET_LOCK (MySQL), pg_try_advisory_lock (PostgreSQL), sp_getapplock (SQL Server).
        var lease = await db.AcquireLockAsync("nightly-import", TimeSpan.FromSeconds(5));
        if (lease is DataLock held)
        {
            await using (held)
            {
                // ... only one process at a time gets here ...
            }
        }
        else Console.WriteLine($"Not acquired: {lease.Error!.Code}");             // data.lock_not_acquired (SQLite: data.unsupported)
        #endregion

        #region errors
        var result = await db.Repository<Customer>().InsertAsync(new Customer { Name = "Dup", Email = "avery@example.com" });
        var message = result switch
        {
            Customer c => $"created {c.Id}",
            ConflictError e => $"conflict: {e.Code}",                            // data.duplicate_key, data.concurrency, data.deadlock
            TimeoutError e => $"timed out: {e.Code}",                            // data.timeout
            UnavailableError e => $"database down: {e.Code}",                    // data.unavailable, cancellation
            ValidationError e => $"bad request: {e.Code}",                       // data.validation, data.translation_failed
            Error e => e.Message,
            null => "no result",
        };
        #endregion
        Check.That(message == "conflict: data.duplicate_key", "errors");
    }
}
