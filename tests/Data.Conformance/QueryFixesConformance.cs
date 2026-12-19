using System.Linq.Expressions;
using CL.Data;
using CL.Data.Errors;
using CL.Data.Execution;
using CL.Data.Mapping;
using CL.Data.Mapping.Conversion;
using CL.Data.Schema;
using CL.Data.Sql;
using CodeLogic.Core.Results;

namespace Data.Conformance;

/// <summary>A row of numbers, text and times for the query-fix tests.</summary>
[Table(Name = "conf_fix_metrics")]
public sealed class Metric
{
    /// <summary>Key.</summary>
    [Column(Primary = true)] public int Id { get; set; }
    /// <summary>An integer.</summary>
    public int Done { get; set; }
    /// <summary>Another integer.</summary>
    public int Total { get; set; }
    /// <summary>Bucket size in minutes.</summary>
    public int Minutes { get; set; }
    /// <summary>A decimal.</summary>
    [Column(Precision = 18, Scale = 4)] public decimal Amount { get; set; }
    /// <summary>Another decimal.</summary>
    [Column(Precision = 18, Scale = 4)] public decimal Fee { get; set; }
    /// <summary>A double.</summary>
    public double Rating { get; set; }
    /// <summary>Text.</summary>
    [Column(Size = 32)] public string Name { get; set; } = "";
    /// <summary>A DateTime (UTC).</summary>
    public DateTime At { get; set; }
    /// <summary>A DateTimeOffset.</summary>
    public DateTimeOffset Seen { get; set; }
    /// <summary>A DateTime in a PostgreSQL <c>timestamp without time zone</c> column.</summary>
    [PostgresColumn(Type = "timestamp(6)")] public DateTime Plain { get; set; }
    /// <summary>A date.</summary>
    public DateOnly Day { get; set; }
}

/// <summary>A typed id.</summary>
/// <param name="Value">The number.</param>
public readonly record struct TicketId(long Value) : IDataValue<TicketId, long>
{
    /// <inheritdoc />
    public static TicketId FromStore(long value) => new(value);
    /// <inheritdoc />
    public long ToStore() => Value;
}

/// <summary>An entity with a typed-id key and date, time and duration columns to sort by.</summary>
[Table(Name = "conf_fix_tickets")]
public sealed class Ticket
{
    /// <summary>Key.</summary>
    [Column(Primary = true, Converter = typeof(DataValueConverter<TicketId, long>))] public TicketId Id { get; set; }
    /// <summary>Due date.</summary>
    public DateOnly Due { get; set; }
    /// <summary>Time of day.</summary>
    public TimeOnly Slot { get; set; }
    /// <summary>Duration.</summary>
    public TimeSpan Length { get; set; }
    /// <summary>State.</summary>
    [Column(Size = 16)] public string State { get; set; } = "new";
}

/// <summary>
/// Queries whose SQL result must equal the .NET result: division, casts, rounding, averages, date functions, cursor
/// paging over converted keys, and decimals bound as parameters.
/// </summary>
public abstract class QueryFixesConformance(ProviderFixture fixture) : ConformanceSuite(fixture)
{
    private async Task CreateAsync<T>()
    {
        var map = EntityAccessorRegistry.Get<T>().ValueOrThrow().Map;
        var table = SchemaBuilder.FromMap(map, Db.Provider, Db.Config).ValueOrThrow();
        (await Db.ExecuteSqlAsync($"DROP TABLE IF EXISTS {Sql.Identifier(table.Name)}")).ValueOrThrow();
        foreach (var statement in Db.Provider.Ddl.Generate(new CreateTableChange(table)))
            (await Db.ExecuteSqlAsync(SqlText.Raw(statement))).ValueOrThrow();
    }

    private static readonly DateTime Base = new(2026, 12, 31, 23, 30, 15, DateTimeKind.Utc);

    private static Metric Row(int id, int done = 0, int total = 1, decimal amount = 0, decimal fee = 1, double rating = 0, string name = "x",
        DateTime? at = null, int minutes = 60)
    {
        var time = at ?? Base;
        return new Metric
        {
            Id = id, Done = done, Total = total, Amount = amount, Fee = fee, Rating = rating, Name = name, Minutes = minutes,
            At = time, Seen = new DateTimeOffset(time), Plain = time, Day = DateOnly.FromDateTime(time),
        };
    }

    private async Task<List<Metric>> SeedAsync(params Metric[] rows)
    {
        await CreateAsync<Metric>();
        (await Db.Repository<Metric>().InsertManyAsync(rows)).ValueOrThrow();
        return [.. rows.OrderBy(r => r.Id)];
    }

    /// <summary>The query returns the rows the compiled predicate keeps.</summary>
    private async Task SameRowsAsync(IReadOnlyList<Metric> rows, Expression<Func<Metric, bool>> predicate, Database? db = null)
    {
        var expected = rows.Where(predicate.Compile()).Select(r => r.Id).ToArray();
        var actual = (await (db ?? Db).Query<Metric>().Where(predicate).OrderBy(m => m.Id).Select(m => m.Id).ToListAsync()).ValueOrThrow();
        Assert.True(expected.SequenceEqual(actual), $"{predicate}: expected rows [{string.Join(", ", expected)}], got [{string.Join(", ", actual)}]");
    }

    /// <summary>The projection returns what the compiled selector computes (numbers within a small tolerance).</summary>
    private async Task SameValuesAsync<TValue>(IReadOnlyList<Metric> rows, Expression<Func<Metric, TValue>> selector, Database? db = null)
    {
        var expected = rows.Select(selector.Compile()).ToArray();
        var actual = (await (db ?? Db).Query<Metric>().OrderBy(m => m.Id).Select(selector).ToListAsync()).ValueOrThrow();
        Assert.Equal(expected.Length, actual.Count);
        for (var i = 0; i < expected.Length; i++)
        {
            var same = (expected[i], actual[i]) switch
            {
                (double e, double a) => Math.Abs(e - a) < 1e-6,
                (decimal e, decimal a) => Math.Abs(e - a) < 0.000001m,
                (DateTime e, DateTime a) => e.Ticks == a.Ticks,
                var (e, a) => Equals(e, a),
            };
            Assert.True(same, $"{selector}, row {rows[i].Id}: expected {expected[i]}, got {actual[i]}");
        }
    }

    // ── Division and casts ──────────────────────────────────────────────────

    private Task<List<Metric>> SeedNumbersAsync() => SeedAsync(
        Row(1, done: 7, total: 2, amount: 10.5m, fee: 4m, rating: 2.5),
        Row(2, done: 6, total: 4, amount: -2.75m, fee: 2m, rating: -3.5),
        Row(3, done: -7, total: 2, amount: 7m, fee: 2m, rating: 7),
        Row(4, done: 1, total: 3, amount: 9.99m, fee: 3m, rating: 0.999));

    [SkippableFact]
    public async Task Integer_division_truncates_like_dotnet()
    {
        RequireProvider();
        var rows = await SeedNumbersAsync();
        var two = 2;
        await SameRowsAsync(rows, m => m.Done / 2 == 3);
        await SameRowsAsync(rows, m => m.Done / 2 == -3);
        await SameRowsAsync(rows, m => m.Done / two == 3);
        await SameRowsAsync(rows, m => m.Done / m.Total * m.Total != m.Done);
        await SameValuesAsync(rows, m => m.Done / 2);
        await SameValuesAsync(rows, m => m.Done / m.Total);
        await SameValuesAsync(rows, m => m.Done / m.Total * 10 + m.Done % m.Total);
    }

    [SkippableFact]
    public async Task Fractional_division_keeps_the_fraction()
    {
        RequireProvider();
        var rows = await SeedNumbersAsync();
        var half = 2.0;
        var divisor = 2m;
        await SameValuesAsync(rows, m => m.Done / 2.0);
        await SameValuesAsync(rows, m => m.Done / half);
        await SameValuesAsync(rows, m => (double)m.Done / m.Total);
        await SameValuesAsync(rows, m => (m.Done + 1.0) / 2);
        await SameValuesAsync(rows, m => (double)m.Done * m.Total / ((double)m.Total * m.Total));
        await SameValuesAsync(rows, m => (decimal)m.Done / m.Total);
        await SameValuesAsync(rows, m => m.Done / 2m);
        await SameValuesAsync(rows, m => m.Amount / m.Fee);          // 7 / 2: SQLite stores both as integers
        await SameValuesAsync(rows, m => m.Amount / 2);
        await SameValuesAsync(rows, m => m.Amount / divisor);
        await SameValuesAsync(rows, m => m.Amount / m.Total);
        await SameValuesAsync(rows, m => m.Rating / m.Total);
        await SameRowsAsync(rows, m => m.Done / 2.0 == 3.5);
        await SameRowsAsync(rows, m => (double)m.Done / m.Total > 1.4);
        await SameRowsAsync(rows, m => m.Amount / m.Fee == 3.5m);
    }

    [SkippableFact]
    public async Task Casts_to_integers_truncate_toward_zero()
    {
        RequireProvider();
        var rows = await SeedNumbersAsync();
        await SameRowsAsync(rows, m => (int)m.Amount == 10);
        await SameRowsAsync(rows, m => (int)m.Amount == -2);
        await SameRowsAsync(rows, m => (int)m.Amount == 9);
        await SameRowsAsync(rows, m => (long)m.Rating == -3);
        await SameRowsAsync(rows, m => (int)(m.Amount * 10) / 3 > 30);
        await SameValuesAsync(rows, m => (int)m.Amount);
        await SameValuesAsync(rows, m => (long)m.Amount);
        await SameValuesAsync(rows, m => (int)m.Rating);
        await SameValuesAsync(rows, m => (long)(m.Rating * 100));
        await SameValuesAsync(rows, m => (int)m.Amount / 3);
    }

    // ── Rounding ────────────────────────────────────────────────────────────

    [SkippableFact]
    public async Task Math_round_rounds_midpoints_to_even_like_dotnet()
    {
        RequireProvider();
        var rows = await SeedAsync(
            Row(1, amount: 2.5m, rating: 2.5), Row(2, amount: 3.5m, rating: 3.5), Row(3, amount: -2.5m, rating: -2.5),
            Row(4, amount: 0.125m, rating: 0.125), Row(5, amount: 2.4m, rating: 2.4), Row(6, amount: 2.6m, rating: 2.6),
            Row(7, amount: 0.375m, rating: 0.375), Row(8, amount: -0.5m, rating: -0.5), Row(9, amount: 7m, rating: 7));
        var digits = 2;

        await SameValuesAsync(rows, m => Math.Round(m.Amount));
        await SameValuesAsync(rows, m => Math.Round(m.Amount, 2));
        await SameValuesAsync(rows, m => Math.Round(m.Amount, digits));
        await SameValuesAsync(rows, m => Math.Round(m.Amount, MidpointRounding.ToEven));
        await SameValuesAsync(rows, m => Math.Round(m.Amount, MidpointRounding.AwayFromZero));
        await SameValuesAsync(rows, m => Math.Round(m.Amount, 2, MidpointRounding.AwayFromZero));
        await SameRowsAsync(rows, m => Math.Round(m.Amount) == 2m);
        await SameRowsAsync(rows, m => Math.Round(m.Amount) == 4m);
        await SameRowsAsync(rows, m => Math.Round(m.Amount, 2) == 0.12m);

        // Doubles: every value here is exact in binary, so the midpoints are real midpoints.
        await SameValuesAsync(rows, m => Math.Round(m.Rating));
        await SameValuesAsync(rows, m => Math.Round(m.Rating, 2));
        await SameValuesAsync(rows, m => Math.Round(m.Rating, MidpointRounding.AwayFromZero));
        await SameRowsAsync(rows, m => Math.Round(m.Rating) == 2.0);
        // SqlFn.Round is SQL ROUND (away from zero), also for a double rounded to digits.
        Assert.Equal([2.5, 3.5, -2.5, 0.13, 2.4, 2.6, 0.38, -0.5, 7.0],
            (await Db.Query<Metric>().OrderBy(m => m.Id).Select(m => SqlFn.Round(m.Rating, 2)).ToListAsync()).ValueOrThrow().Select(v => Math.Round(v, 6)));

        Expression<Func<Metric, bool>> towardZero = m => Math.Round(m.Amount, MidpointRounding.ToZero) == 2m;
        Assert.Equal(DataErrors.TranslationFailedCode, (await Db.Query<Metric>().Where(towardZero).ToListAsync()).Error!.Code);
    }

    // ── Averages ────────────────────────────────────────────────────────────

    [SkippableFact]
    public async Task Average_of_an_integer_column_is_not_truncated()
    {
        RequireProvider();
        await SeedAsync(Row(1, done: 1, total: 1), Row(2, done: 2, total: 1), Row(3, done: 4, total: 2), Row(4, done: 5, total: 2));
        var q = Db.Query<Metric>();

        Assert.Equal(1.5, (await q.Where(m => m.Total == 1).AverageAsync(m => m.Done)).ValueOrThrow()!.Value, 6);
        Assert.Equal(1.5, (await q.Where(m => m.Total == 1).AverageAsync(m => (double)m.Done)).ValueOrThrow()!.Value, 6);
        Assert.Equal(1.5, (await q.Where(m => m.Total == 1).AverageAsync(m => (long)m.Done)).ValueOrThrow()!.Value, 6);
        Assert.Null((await q.Where(m => m.Total == 99).AverageAsync(m => m.Done)).ValueOrThrow());

        var groups = (await q.GroupBy(m => m.Total).OrderBy(g => g.Key)
            .Select(g => new { g.Key, Plain = g.Average(m => m.Done), Cast = g.Average(m => (double)m.Done) }).ToListAsync()).ValueOrThrow();
        Assert.Equal([(1, 1.5, 1.5), (2, 4.5, 4.5)], groups.Select(g => (g.Key, Math.Round(g.Plain, 6), Math.Round(g.Cast, 6))));
    }

    // ── Take/Skip on the source of a join, a group or an aggregate ──────────

    [SkippableFact]
    public async Task Paging_that_cannot_be_applied_is_an_error_not_ignored()
    {
        RequireProvider();
        var products = new[]
        {
            new Product { Sku = "A", Name = "a", Price = 1m, Stock = 1 },
            new Product { Sku = "B", Name = "b", Price = 2m, Stock = 2 },
            new Product { Sku = "C", Name = "c", Price = 3m, Stock = 3 },
        };
        (await Db.Repository<Product>().InsertManyAsync(products)).ValueOrThrow();
        (await Db.Repository<ProductTag>().InsertManyAsync(products.Select(p => new ProductTag { ProductId = p.Id, Tag = "t", Weight = 1 }).ToArray())).ValueOrThrow();
        var top = Db.Query<Product>().OrderBy(p => p.Sku).Take(1);
        var rest = Db.Query<Product>().OrderBy(p => p.Sku).Skip(1);

        Assert.Equal(DataErrors.ValidationCode, (await top.SumAsync(p => p.Stock)).Error!.Code);
        Assert.Equal(DataErrors.ValidationCode, (await top.MinAsync(p => p.Stock)).Error!.Code);
        Assert.Equal(DataErrors.ValidationCode, (await rest.MaxAsync(p => p.Stock)).Error!.Code);
        Assert.Equal(DataErrors.ValidationCode, (await top.AverageAsync(p => p.Stock)).Error!.Code);
        Assert.Equal(DataErrors.ValidationCode, (await top.AverageAsync(p => p.Price)).Error!.Code);
        Assert.Equal(DataErrors.ValidationCode,
            (await top.Join<ProductTag>((p, t) => t.ProductId == p.Id).Select((p, t) => p.Sku).ToListAsync()).Error!.Code);
        Assert.Equal(DataErrors.ValidationCode, (await rest.LeftJoin<ProductTag>((p, t) => t.ProductId == p.Id).CountAsync()).Error!.Code);
        Assert.Equal(DataErrors.ValidationCode,
            (await top.GroupBy(p => p.Name).Select(g => new { g.Key, N = g.Count() }).ToListAsync()).Error!.Code);

        // Unchanged: CountAsync documents that it ignores paging, and paging the join or the groups themselves works.
        Assert.Equal(3L, (await top.CountAsync()).ValueOrThrow());
        Assert.Equal(6, (await Db.Query<Product>().SumAsync(p => p.Stock)).ValueOrThrow());
        Assert.Equal(6, (await Db.Query<Product>().Skip(0).SumAsync(p => p.Stock)).ValueOrThrow());
        Assert.Equal(["A"], (await Db.Query<Product>().Join<ProductTag>((p, t) => t.ProductId == p.Id).OrderBy((p, t) => p.Sku).Take(1)
            .Select((p, t) => p.Sku).ToListAsync()).ValueOrThrow());
        Assert.Equal(["a"], (await Db.Query<Product>().GroupBy(p => p.Name).OrderBy(g => g.Key).Take(1).Select(g => g.Key).ToListAsync()).ValueOrThrow());
    }

    [SkippableFact]
    public async Task Any_counts_the_rows_left_after_skip()
    {
        RequireProvider();
        (await Db.Repository<Product>().InsertManyAsync(
        [
            new Product { Sku = "A", Name = "a", Price = 1m, Stock = 1 },
            new Product { Sku = "B", Name = "b", Price = 2m, Stock = 2 },
            new Product { Sku = "C", Name = "c", Price = 3m, Stock = 3 },
        ])).ValueOrThrow();
        var all = Db.Query<Product>();

        Assert.True((await all.AnyAsync()).ValueOrThrow());
        Assert.True((await all.Skip(2).AnyAsync()).ValueOrThrow());
        Assert.False((await all.Skip(3).AnyAsync()).ValueOrThrow());
        Assert.True((await all.OrderByDescending(p => p.Sku).Skip(1).Take(5).AnyAsync(p => p.Stock < 3)).ValueOrThrow());
        Assert.False((await all.Where(p => p.Stock > 1).Skip(2).AnyAsync()).ValueOrThrow());
        Assert.False((await all.Take(0).AnyAsync()).ValueOrThrow());
        foreach (var limit in new[] { 1, 0, 1, 0 })
        {
            var paged = all.OrderBy(p => p.Sku).Skip(1).Take(limit);
            Assert.Equal(limit == 0 ? null : "B", (await paged.FirstOrDefaultAsync()).ValueOrThrow()?.Sku);
            Assert.Equal(limit == 0 ? null : "B", (await paged.Select(p => p.Sku).FirstOrDefaultAsync()).ValueOrThrow());
        }
        var empty = CL.Data.Query.CompiledQuery.For<Product, int>((q, n) => q.Where(p => p.Stock >= n).Skip(1).Take(0));
        Assert.Null((await empty.FirstOrDefaultAsync(Db, 0)).ValueOrThrow());
        Assert.Null((await all.GroupBy(p => p.Sku).Skip(1).Take(0).Select(g => g.Key).FirstOrDefaultAsync()).ValueOrThrow());
        Assert.True((await all.Take(2).AnyAsync()).ValueOrThrow());
    }

    // ── Cursor paging and UpdateAndGet over converted keys ──────────────────

    [SkippableFact]
    public async Task Update_and_get_batches_composite_keys_without_losing_or_repeating_rows()
    {
        RequireProvider();
        var rows = Enumerable.Range(1, 1200).Select(i => new ProductTag { ProductId = i, Tag = "batch", Weight = 1 }).ToArray();
        (await Db.Repository<ProductTag>().InsertManyAsync(rows)).ValueOrThrow();
        var updated = (await Db.Query<ProductTag>().AllRows().UpdateAndGetAsync(t => new ProductTag { Weight = t.Weight + 1 })).ValueOrThrow();
        Assert.Equal(rows.Select(t => t.ProductId), updated.Select(t => t.ProductId).Order());
        Assert.All(updated, t => Assert.Equal(2, t.Weight));
    }

    [SkippableFact]
    public async Task Failed_later_update_batch_rolls_back_earlier_batches_inside_a_caller_transaction()
    {
        RequireProvider();
        var rows = Enumerable.Range(1, 1200).Select(i => new ProductTag { ProductId = i, Tag = "rollback", Weight = i }).ToArray();
        (await Db.Repository<ProductTag>().InsertManyAsync(rows)).ValueOrThrow();
        var weight = Sql.Identifier(nameof(ProductTag.Weight));
        (await Db.ExecuteSqlAsync($"CREATE UNIQUE INDEX audit_unique_weight ON conf_tags ({weight})")).ValueOrThrow();
        try
        {
            await using var tx = (await Db.BeginTransactionAsync()).ValueOrThrow();
            var updated = await tx.Db.Query<ProductTag>().OrderBy(t => t.ProductId)
                .UpdateAndGetAsync(t => new ProductTag { Weight = t.ProductId == 1200 ? -1 : -t.Weight });
            Assert.True(updated.IsFailure);
            Assert.Equal(0, (await tx.Db.Query<ProductTag>().Where(t => t.Weight < 0).CountAsync()).ValueOrThrow());
            (await tx.CommitAsync()).ThrowIfFailure();
        }
        finally
        {
            var drop = Db.Provider.Name is "mysql" or "sqlserver" ? "DROP INDEX audit_unique_weight ON conf_tags" : "DROP INDEX audit_unique_weight";
            (await Db.ExecuteSqlAsync(SqlText.Raw(drop))).ValueOrThrow();
        }
    }

    [SkippableFact]
    public async Task Utc_buckets_start_at_or_before_pre_epoch_timestamps()
    {
        RequireProvider();
        await SeedAsync(Row(1, at: DateTime.UnixEpoch.AddSeconds(-61)), Row(2, at: DateTime.UnixEpoch.AddSeconds(-60)),
            Row(3, at: DateTime.UnixEpoch.AddSeconds(-59)), Row(4, at: DateTime.UnixEpoch.AddSeconds(-1)));
        var actual = (await Db.Query<Metric>().OrderBy(m => m.Id).Select(m => SqlFn.BucketUtc(m.At, 60)).ToListAsync()).ValueOrThrow();
        Assert.Equal(new[] { -120, -60, -60, -60 }.Select(s => DateTime.UnixEpoch.AddSeconds(s)), actual);
    }

    private async Task<List<Ticket>> SeedTicketsAsync()
    {
        await CreateAsync<Ticket>();
        Ticket[] tickets =
        [
            new() { Id = new(42), Due = new(2026, 12, 4), Slot = new(9, 30), Length = TimeSpan.FromMinutes(90) },
            new() { Id = new(7), Due = new(2026, 12, 4), Slot = new(8, 0), Length = TimeSpan.FromMinutes(15) },
            new() { Id = new(100), Due = new(2026, 11, 30), Slot = new(17, 45, 30), Length = TimeSpan.FromMinutes(45) },
            new() { Id = new(3), Due = new(2027, 1, 1), Slot = new(0, 0, 1), Length = TimeSpan.FromHours(3) },
            new() { Id = new(55), Due = new(2026, 12, 5), Slot = new(9, 30), Length = TimeSpan.FromMinutes(15) },
        ];
        (await Db.Repository<Ticket>().InsertManyAsync(tickets)).ValueOrThrow();
        return [.. tickets];
    }

    private static async Task<List<long>> AllPagesAsync(CL.Data.Query.QueryBuilder<Ticket> query, int pageSize)
    {
        List<long> ids = [];
        string? cursor = null;
        for (var page = 0; page < 20; page++)
        {
            var result = (await query.ToCursorPageAsync(pageSize, cursor)).ValueOrThrow();
            ids.AddRange(result.Items.Select(t => t.Id.Value));
            cursor = result.NextCursor;
            if (cursor is null) return ids;
        }
        throw new InvalidOperationException("Cursor paging did not end.");
    }

    [SkippableFact]
    public async Task Cursor_paging_works_for_typed_id_keys_and_date_time_sorts()
    {
        RequireProvider();
        var tickets = await SeedTicketsAsync();
        var q = Db.Query<Ticket>();

        Assert.Equal(tickets.OrderBy(t => t.Id.Value).Select(t => t.Id.Value), await AllPagesAsync(q, 2));
        Assert.Equal(tickets.OrderBy(t => t.Due).ThenBy(t => t.Id.Value).Select(t => t.Id.Value), await AllPagesAsync(q.OrderBy(t => t.Due), 2));
        Assert.Equal(tickets.OrderBy(t => t.Slot).ThenBy(t => t.Id.Value).Select(t => t.Id.Value), await AllPagesAsync(q.OrderBy(t => t.Slot), 1));
        Assert.Equal(tickets.OrderByDescending(t => t.Length).ThenByDescending(t => t.Id.Value).Select(t => t.Id.Value),
            await AllPagesAsync(q.OrderByDescending(t => t.Length), 2));
        Assert.Equal(tickets.OrderByDescending(t => t.Id.Value).Select(t => t.Id.Value), await AllPagesAsync(q.OrderByDescending(t => t.Id), 3));
    }

    [SkippableFact]
    public async Task Update_and_get_works_for_typed_id_keys()
    {
        RequireProvider();
        await SeedTicketsAsync();
        var taken = (await Db.Query<Ticket>().Where(t => t.State == "new").OrderBy(t => t.Due).ThenBy(t => t.Slot).Take(2)
            .UpdateAndGetAsync(t => new Ticket { State = "taken" })).ValueOrThrow();

        Assert.Equal([7L, 100L], taken.Select(t => t.Id.Value).Order());
        Assert.All(taken, t => Assert.Equal("taken", t.State));
        Assert.Equal(3L, (await Db.Query<Ticket>().Where(t => t.State == "new").CountAsync()).ValueOrThrow());
    }

    // ── Dates ───────────────────────────────────────────────────────────────

    private Task<List<Metric>> SeedTimesAsync() => SeedAsync(
        Row(1, at: Base),                                                               // 2026-12-31 23:30:15, a Thursday
        Row(2, at: new DateTime(2026, 12, 31, 0, 0, 0, DateTimeKind.Utc)),
        Row(3, at: new DateTime(2027, 1, 1, 0, 10, 0, DateTimeKind.Utc), minutes: 30),
        Row(4, at: new DateTime(2026, 6, 15, 12, 44, 59, 999, DateTimeKind.Utc), minutes: 15));

    [SkippableFact]
    public async Task Date_and_bucket_compare_with_bound_values()
    {
        RequireProvider();
        var rows = await SeedTimesAsync();
        var day = new DateTime(2026, 12, 31);
        var offsetDay = new DateTimeOffset(day, TimeSpan.Zero);
        var hour = new DateTime(2026, 12, 31, 23, 0, 0, DateTimeKind.Utc);
        var offsetHour = new DateTimeOffset(hour);
        var q = Db.Query<Metric>().OrderBy(m => m.Id);

        Assert.Equal([1, 2], (await q.Where(m => m.Seen.Date == day).Select(m => m.Id).ToListAsync()).ValueOrThrow());
        Assert.Equal([1, 2], (await q.Where(m => m.At.Date == day).Select(m => m.Id).ToListAsync()).ValueOrThrow());
        Assert.Equal([1, 2, 3], (await q.Where(m => m.At.Date >= day).Select(m => m.Id).ToListAsync()).ValueOrThrow());
        Assert.Equal([3], (await q.Where(m => m.Seen.Date > day).Select(m => m.Id).ToListAsync()).ValueOrThrow());
        Assert.Equal([1, 2], (await q.Where(m => SqlFn.Date(m.At) == day).Select(m => m.Id).ToListAsync()).ValueOrThrow());
        Assert.Equal([1, 2], (await q.Where(m => SqlFn.Date(m.Seen) == offsetDay).Select(m => m.Id).ToListAsync()).ValueOrThrow());
        Assert.Equal([4], (await q.Where(m => SqlFn.Date(m.Seen) < offsetDay).Select(m => m.Id).ToListAsync()).ValueOrThrow());

        Assert.Equal([1], (await q.Where(m => SqlFn.BucketUtc(m.Seen, 3600) == offsetHour).Select(m => m.Id).ToListAsync()).ValueOrThrow());
        Assert.Equal([1], (await q.Where(m => SqlFn.BucketUtc(m.At, 3600) == hour).Select(m => m.Id).ToListAsync()).ValueOrThrow());
        Assert.Equal([1, 3], (await q.Where(m => SqlFn.BucketUtc(m.At, 3600) >= hour).Select(m => m.Id).ToListAsync()).ValueOrThrow());

        Assert.Equal(rows.Select(r => r.At.Date), (await q.Select(m => m.At.Date).ToListAsync()).ValueOrThrow());
        Assert.Equal(rows.Select(r => new DateTimeOffset(r.At.Date, TimeSpan.Zero)), (await q.Select(m => SqlFn.Date(m.Seen)).ToListAsync()).ValueOrThrow());
        var days = (await Db.Query<Metric>().GroupBy(m => m.At.Date).OrderBy(g => g.Key).Select(g => new { g.Key, N = g.Count() }).ToListAsync()).ValueOrThrow();
        Assert.Equal([(new DateTime(2026, 6, 15), 1), (day, 2), (new DateTime(2027, 1, 1), 1)], days.Select(d => (d.Key, d.N)));
    }

    [SkippableFact]
    public async Task Bucket_seconds_may_be_an_expression()
    {
        RequireProvider();
        var rows = await SeedTimesAsync();
        static DateTime Bucket(DateTime value, int seconds) => new(value.Ticks / (seconds * TimeSpan.TicksPerSecond) * (seconds * TimeSpan.TicksPerSecond), DateTimeKind.Utc);
        var q = Db.Query<Metric>().OrderBy(m => m.Id);

        Assert.Equal(rows.Select(r => Bucket(r.At, r.Minutes * 60)), (await q.Select(m => SqlFn.BucketUtc(m.At, m.Minutes * 60)).ToListAsync()).ValueOrThrow());
        Assert.Equal(rows.Select(r => Bucket(r.At, 60 + r.Minutes)), (await q.Select(m => SqlFn.BucketUtc(m.At, 60 + m.Minutes)).ToListAsync()).ValueOrThrow());
        Assert.Equal(rows.Select(r => new DateTimeOffset(Bucket(r.At, 86400))),
            (await q.Select(m => SqlFn.BucketUtc(m.Seen, 86400)).ToListAsync()).ValueOrThrow());
    }

    /// <summary>Date parts, dates and buckets are UTC whatever time zone the session has (PostgreSQL and MySQL have one per session).</summary>
    [SkippableFact]
    public async Task Date_functions_do_not_follow_the_session_time_zone()
    {
        RequireProvider();
        var rows = await SeedTimesAsync();
        var day = new DateTime(2026, 12, 31);
        var (setZone, readZone, zone) = Db.Provider.Name switch
        {
            "postgresql" => ("SET LOCAL TIME ZONE 'Asia/Tokyo'", "SELECT current_setting('TimeZone')", "Asia/Tokyo"),
            "mysql" => ("SET time_zone = '+09:00'", "SELECT @@session.time_zone", "+09:00"),
            _ => (null, null, null),
        };

        (await Db.InTransactionAsync(async (tx, ct) =>
        {
            if (setZone is not null) (await tx.Db.ExecuteSqlAsync(SqlText.Raw(setZone), ct)).ValueOrThrow();
            try
            {
                var db = tx.Db;
                if (readZone is not null) Assert.Equal(zone, (await db.SqlScalarAsync<string>(SqlText.Raw(readZone), ct)).ValueOrThrow());
                var q = db.Query<Metric>().OrderBy(m => m.Id);
                await SameValuesAsync(rows, m => m.Seen.Year, db);
                await SameValuesAsync(rows, m => m.Seen.Month, db);
                await SameValuesAsync(rows, m => m.Seen.Day, db);
                await SameValuesAsync(rows, m => m.Seen.Hour, db);
                await SameValuesAsync(rows, m => m.Seen.Minute, db);
                await SameValuesAsync(rows, m => m.Seen.Second, db);
                await SameValuesAsync(rows, m => (int)m.Seen.DayOfWeek, db);
                await SameValuesAsync(rows, m => m.At.Year * 10000 + m.At.Month * 100 + m.At.Day, db);
                await SameValuesAsync(rows, m => m.At.Hour * 10000 + m.At.Minute * 100 + m.At.Second, db);
                await SameValuesAsync(rows, m => (int)m.At.DayOfWeek, db);
                // A timestamp without time zone (PostgreSQL) and a date hold no zone; their parts are read as stored.
                await SameValuesAsync(rows, m => m.Plain.Year * 10000 + m.Plain.Month * 100 + m.Plain.Day, db);
                await SameValuesAsync(rows, m => m.Plain.Hour * 10000 + m.Plain.Minute * 100 + m.Plain.Second, db);
                await SameValuesAsync(rows, m => (int)m.Plain.DayOfWeek, db);
                await SameValuesAsync(rows, m => m.Day.Year * 10000 + m.Day.Month * 100 + m.Day.Day, db);
                await SameValuesAsync(rows, m => (int)m.Day.DayOfWeek, db);
                await SameRowsAsync(rows, m => m.Seen.Year == 2027, db);
                await SameRowsAsync(rows, m => m.Seen.Hour == 23 && m.Seen.Day == 31, db);

                Assert.Equal([1, 2], (await q.Where(m => m.Seen.Date == day).Select(m => m.Id).ToListAsync(ct)).ValueOrThrow());
                Assert.Equal([1, 2], (await q.Where(m => m.Plain.Date == day).Select(m => m.Id).ToListAsync(ct)).ValueOrThrow());
                Assert.Equal(rows.Select(r => r.At.Date), (await q.Select(m => m.At.Date).ToListAsync(ct)).ValueOrThrow());
                Assert.Equal(rows.Select(r => r.At.Date), (await q.Select(m => SqlFn.BucketUtc(m.At, 86400)).ToListAsync(ct)).ValueOrThrow());
                Assert.Equal(rows.Select(r => new DateTimeOffset(r.At.Date, TimeSpan.Zero)),
                    (await q.Select(m => SqlFn.BucketUtc(m.Seen, 86400)).ToListAsync(ct)).ValueOrThrow());
                Assert.Equal([1, 2], (await q.Where(m => SqlFn.BucketUtc(m.At, 86400) == day).Select(m => m.Id).ToListAsync(ct)).ValueOrThrow());
            }
            finally
            {
                if (Db.Provider.Name == "mysql") (await tx.Db.ExecuteSqlAsync(SqlText.Raw("SET time_zone = DEFAULT"), ct)).ValueOrThrow();
            }
            return Result.Success();
        })).ThrowIfFailure();
    }

    // ── Strings and signs ───────────────────────────────────────────────────

    [SkippableFact]
    public async Task Length_counts_trailing_spaces_and_double_negation_is_not_a_comment()
    {
        RequireProvider();
        var rows = await SeedAsync(Row(1, done: 5, name: "ab "), Row(2, done: -3, name: "abc"), Row(3, done: 0, name: "ab"), Row(4, name: " "));

        await SameRowsAsync(rows, m => m.Name.Length == 3);
        await SameRowsAsync(rows, m => m.Name.Length == 1);
        await SameValuesAsync(rows, m => m.Name.Length);
        await SameValuesAsync(rows, m => m.Name.Substring(1));
        await SameValuesAsync(rows, m => -(-m.Done));
        await SameValuesAsync(rows, m => -(-(-m.Done)) - -m.Done);
        await SameRowsAsync(rows, m => -(-m.Done) > 0);
    }

    // ── Captured decimals ───────────────────────────────────────────────────

    [SkippableFact]
    public async Task Captured_decimals_compare_numerically_with_computed_values_and_aggregates()
    {
        RequireProvider();
        var rows = await SeedAsync(
            Row(1, done: 3, total: 1, amount: 2.5m, fee: 4m), Row(2, done: 2, total: 1, amount: 4m, fee: 0.25m),
            Row(3, done: 10, total: 2, amount: 1234567.8912m, fee: 1m), Row(4, done: 1, total: 2, amount: 0.1m, fee: 0.2m));
        decimal min = 6m, limit = 7.4m, sum = 4.25m, tenth = 0.3m, exact = 1234567.8912m;   // sums that are exact in binary too: SQLite adds as doubles

        await SameRowsAsync(rows, m => m.Amount * m.Done > limit);
        await SameRowsAsync(rows, m => m.Amount * m.Done >= 7.5m);
        await SameRowsAsync(rows, m => m.Amount + m.Fee == sum);
        await SameRowsAsync(rows, m => m.Amount * 2 > tenth);
        await SameRowsAsync(rows, m => m.Amount == exact);
        Assert.Equal([1, 2, 4], (await Db.Query<Metric>().Where(m => SqlFn.Coalesce(m.Amount, min) < min).OrderBy(m => m.Id).Select(m => m.Id).ToListAsync()).ValueOrThrow());
        await SameRowsAsync(rows, m => (m.Done > 2 ? m.Amount : limit) > min);

        var groups = (await Db.Query<Metric>().GroupBy(m => m.Total).Having(g => g.Sum(m => m.Amount) > min).OrderBy(g => g.Key)
            .Select(g => new { g.Key, Sum = g.Sum(m => m.Amount) }).ToListAsync()).ValueOrThrow();
        Assert.Equal([(1, 6.5m), (2, 1234567.9912m)], groups.Select(g => (g.Key, g.Sum)));
        Assert.Empty((await Db.Query<Metric>().GroupBy(m => m.Total).Having(g => g.Sum(m => m.Amount) > exact + 1).Select(g => g.Key).ToListAsync()).ValueOrThrow());

        // Stored decimals keep their digits.
        Assert.Equal(rows.Select(r => r.Amount), (await Db.Query<Metric>().OrderBy(m => m.Id).Select(m => m.Amount).ToListAsync()).ValueOrThrow());
        (await Db.Query<Metric>().Where(m => m.Id == 4).UpdateAsync(m => new Metric { Amount = m.Amount + tenth, Fee = exact })).ValueOrThrow();
        var updated = (await Db.Repository<Metric>().GetByIdAsync(4)).ValueOrThrow()!;
        Assert.Equal((0.4m, exact), (updated.Amount, updated.Fee));
    }
}
