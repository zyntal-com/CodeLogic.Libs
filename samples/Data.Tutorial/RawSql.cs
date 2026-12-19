using CL.Data.Bulk;
using CL.Data.Execution;
using CL.Data.Sql;
using CodeLogic.Core.Results;

namespace Tutorial;

/// <summary>A row type for a raw query: columns map to properties by name.</summary>
public sealed class SkuCount
{
    /// <summary>The SKU.</summary>
    public string Sku { get; set; } = "";
    /// <summary>Units ordered.</summary>
    public long Units { get; set; }
}

static class RawSqlLesson
{
    public static async Task RunAsync(Database db)
    {
        #region raw-query
        var min = 5m;
        // Interpolated values become parameters (@p0, @p1, ...), never SQL text.
        var names = (await db.SqlQueryAsync<string>($"SELECT Name FROM tut_products WHERE Price > {min} ORDER BY Name")).ValueOrThrow();

        var top = (await db.SqlQueryAsync<SkuCount>($"""
            SELECT p.Sku AS Sku, SUM(l.Quantity) AS Units
            FROM tut_order_lines l JOIN tut_products p ON p.Id = l.ProductId
            GROUP BY p.Sku ORDER BY Units DESC
            """)).ValueOrThrow();                                               // columns map to properties by name

        var revenue = (await db.SqlScalarAsync<decimal>($"SELECT SUM(Total) FROM tut_orders")).ValueOrThrow();

        var pairs = (await db.SqlReadAsync($"SELECT Id, Sku FROM tut_products ORDER BY Id",
            r => (Id: r.GetInt64(0), Sku: r.GetString(1)))).ValueOrThrow();     // read the DbDataReader yourself
        #endregion
        Check.That(names.Count > 0 && top.Count > 0 && top[0].Units >= 2 && revenue > 0 && pairs.Count > 0, "raw-query");

        #region raw-write
        var sku = "PEN";
        var changed = (await db.ExecuteSqlAsync($"UPDATE tut_products SET Stock = Stock + 1 WHERE Sku = {sku}")).ValueOrThrow();   // 1
        // A raw write runs on the primary and drops this connection's cached query results.

        var trusted = SqlText.Raw("SELECT COUNT(*) FROM tut_categories");      // only for text you built yourself
        var count = (await db.SqlScalarAsync<long>(trusted)).ValueOrThrow();
        #endregion
        Check.That(changed == 1 && count == 2, "raw-write");

        #region intent
        // Mark what a statement does when CL.Data cannot tell from the text (routing, retries, cache).
        var serverTime = (await db.SqlScalarAsync<string>($"SELECT datetime('now')", SqlIntent.ReadPrimary)).ValueOrThrow();
        #endregion
        Check.That(serverTime is not null, "intent");

        #region connection
        // Escape hatch: the driver's own connection (and transaction, inside a transaction view).
        var version = (await db.WithConnectionAsync((connection, transaction, ct) =>
            ValueTask.FromResult(connection.ServerVersion))).ValueOrThrow();
        #endregion
        Check.That(!string.IsNullOrEmpty(version), "connection");

        var categoryId = (await db.Query<Category>().FirstOrDefaultAsync()).ValueOrThrow()!.Id;
        #region bulk
        var rows = Enumerable.Range(1, 5_000).Select(i => new Product
        {
            Sku = $"BULK-{i:D5}", Name = $"Bulk item {i}", CategoryId = categoryId, Price = 1m + i % 10, Stock = i % 50,
        });
        var receipt = (await db.Bulk<Product>().InsertAsync(rows, new BulkOptions { ChunkSize = 1_000 })).ValueOrThrow();
        Console.WriteLine($"{receipt.Rows} rows in {receipt.Duration.TotalMilliseconds:0} ms (native path: {receipt.Native})");
        // Audit columns are stamped as on any insert; generated ids are not read back.
        #endregion
        Check.That(receipt.Rows == 5_000, "bulk");
    }
}
