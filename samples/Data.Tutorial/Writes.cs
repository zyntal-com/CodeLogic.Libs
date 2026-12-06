using CL.Data;
using CL.Data.Execution;
using CL.Data.Mapping;
using CL.Data.Query;
using CL.Data.Sql;
using CL.Data.Writes;
using CodeLogic.Core.Results;

namespace Tutorial;

static class WritesLesson
{
    public static async Task RunAsync(Database db)
    {
        var categoryId = (await db.Query<Category>().FirstOrDefaultAsync()).ValueOrThrow()!.Id;

        #region insert
        var products = db.Repository<Product>();
        var stapler = (await products.InsertAsync(new Product
        {
            Sku = "STAPLER", Name = "Stapler", CategoryId = categoryId, Price = 12.00m, Stock = 10,
        })).ValueOrThrow();
        // Filled in by CL.Data: stapler.Id (generated), CreatedAt/UpdatedAt (UTC now), Version (1).

        var added = (await products.InsertManyAsync([
            new Product { Sku = "CLIP", Name = "Paper clips", CategoryId = categoryId, Price = 0.50m, Stock = 500 },
            new Product { Sku = "TAPE", Name = "Tape",        CategoryId = categoryId, Price = 2.00m, Stock = 80 },
        ])).ValueOrThrow();                                                                    // 2 rows, multi-row INSERT
        #endregion
        Check.That(stapler.Id > 0 && stapler.CreatedAt != default && added == 2, "insert");

        #region duplicate
        var again = await products.InsertAsync(new Product { Sku = "STAPLER", Name = "Copy", CategoryId = categoryId });
        if (again is ConflictError conflict)
            Console.WriteLine(conflict.Code);                                                  // data.duplicate_key
        #endregion
        Check.That(again is ConflictError { Code: "data.duplicate_key" }, "duplicate");

        #region update
        stapler.Price = 13.50m;
        stapler = (await products.UpdateAsync(stapler)).ValueOrThrow();                      // all columns; Version 1 -> 2

        stapler = (await products.UpdateAsync(stapler, p => p.Stock -= 1)).ValueOrThrow();    // change and save in one call

        var before = products.Snapshot(stapler).ValueOrThrow();
        stapler.Description = "Staples up to 20 sheets";
        stapler = (await products.UpdateAsync(stapler, before)).ValueOrThrow();               // only the changed column is sent

        stapler.Name = "Heavy stapler";
        stapler = (await products.UpdateAsync(stapler, [p => p.Name])).ValueOrThrow();        // only the listed columns
        #endregion
        Check.That(stapler.Version == 5 && stapler.Stock == 9 && stapler.Price == 13.50m, "update");

        #region delete
        var tape = (await db.Query<Product>().FirstOrDefaultAsync(p => p.Sku == "TAPE")).ValueOrThrow()!;
        var deleted = (await products.DeleteAsync(tape)).ValueOrThrow();                     // soft delete: sets DeletedAt
        var hidden = (await products.GetByIdAsync(tape.Id)).ValueOrThrow();                  // null: soft-deleted rows are filtered
        var stillThere = (await db.Query<Product>().IncludeDeleted()
            .FirstOrDefaultAsync(p => p.Id == tape.Id)).ValueOrThrow();                        // found, DeletedAt set

        (await products.HardDeleteAsync(tape)).ValueOrThrow();                                // DELETE FROM ...
        var byId = (await products.DeleteByIdAsync(999_999)).ValueOrThrow();                  // false: no such row
        #endregion
        Check.That(deleted && hidden is null && stillThere?.DeletedAt is not null && !byId, "delete");

        #region set-based
        var retired = (await db.Query<Product>()
            .Where(p => p.Stock == 0)
            .UpdateAsync(p => new Product { Status = ProductStatus.Retired })).ValueOrThrow();  // UPDATE ... WHERE: 1 row (LAMP)

        var cheapRaise = (await db.Query<Product>()
            .Where(p => p.Price < 1m)
            .UpdateAsync(p => new Product { Price = p.Price * 2 })).ValueOrThrow();             // expressions over columns

        var removed = (await db.Query<Product>()
            .Where(p => p.Sku == "CLIP")
            .DeleteAsync()).ValueOrThrow();                                                    // soft delete; DeleteAsync(hard: true) removes
        #endregion
        Check.That(retired == 1 && cheapRaise == 1 && removed == 1, "set-based");

        (await db.Schema.SyncAsync<PageHits>()).ValueOrThrow();
        #region upsert
        var hits = db.Repository<PageHits>();
        var today = "2026-03-01";
        (await hits.UpsertAsync(new PageHits { Page = "/", Day = today, Hits = 1 })).ValueOrThrow();   // inserted
        (await hits.UpsertAsync(new PageHits { Page = "/", Day = today, Hits = 7 })).ValueOrThrow();   // same key: updated to 7

        // Insert, or add to the counter when the row exists: one statement, no race.
        (await hits.UpsertWithIncrementsAsync(new PageHits { Page = "/", Day = today, Hits = 3 }, [h => h.Hits])).ValueOrThrow();   // 10

        var outcome = (await hits.InsertIgnoreAsync(new PageHits { Page = "/", Day = today, Hits = 99 })).ValueOrThrow();   // InsertOutcome.Duplicate
        var row = (await hits.GetByKeyAsync(EntityKey.Of("/", today))).ValueOrThrow();                                      // composite key lookup
        #endregion
        Check.That(outcome == InsertOutcome.Duplicate && row?.Hits == 10, "upsert");

        #region counters
        (await products.IncrementAsync(stapler.Id, p => p.Stock, 5)).ValueOrThrow();          // Stock = Stock + 5, no read
        (await products.DecrementAsync(stapler.Id, p => p.Stock)).ValueOrThrow();             // Stock = Stock - 1
        (await products.AdjustAsync(stapler.Id, p => p.Price, -0.50m)).ValueOrThrow();        // any signed delta
        #endregion
        var after = (await products.GetByIdAsync(stapler.Id)).ValueOrThrow()!;
        Check.That(after.Stock == 13 && after.Price == 13.00m, "counters");

        (await db.Repository<Job>().InsertManyAsync([
            new Job { Kind = "email" }, new Job { Kind = "email" }, new Job { Kind = "report" },
        ])).ValueOrThrow();
        #region queue
        // A worker claims the oldest pending job: SELECT ... FOR UPDATE SKIP LOCKED, then UPDATE, in one transaction.
        // Other workers skip the locked row instead of waiting (SQLite serializes writers instead).
        var claimed = (await db.Query<Job>()
            .Where(j => j.State == JobState.Pending)
            .OrderBy(j => j.Id).Take(1)
            .ForUpdate(LockWait.SkipLocked)
            .UpdateAndGetAsync(j => new Job { State = JobState.Running })).ValueOrThrow();   // List<Job> with the new values
        #endregion
        Check.That(claimed.Count == 1 && claimed[0].State == JobState.Running, "queue");
    }
}
