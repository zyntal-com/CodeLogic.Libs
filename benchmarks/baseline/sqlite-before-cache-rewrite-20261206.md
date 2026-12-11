# SQLite CPU baseline before the cache and read-path rewrite (2026-12-06)

`main` at `402b81a` plus the two fixes of the baseline PR. AMD Ryzen 9 9950X, Windows 11, .NET 11.0.0, local SQLite
file, 1,000 seeded rows. Taken with the quick profiler (adaptive warm-up, then about 1.5 s per scenario), so the
allocation column is exact and the time column is good to roughly ±10%.

    dotnet run -c Release --project benchmarks/Data.Benchmarks -- --quick Cached
    dotnet run -c Release --project benchmarks/Data.Benchmarks -- --quick 100
    dotnet run -c Release --project benchmarks/Data.Benchmarks -- --scaling

## Result-cache hits (nothing reaches the database)

| Scenario | Allocated | Time |
|---|---|---|
| `Query().Where().WithCache().FirstOrDefaultAsync()` | 2,864 B | 2.4 µs ¹ |
| Compiled query with `WithCache` | 680 B | 0.8–1.0 µs |
| `Repository.GetByIdAsync` on the entity cache | 720 B | 0.9–1.1 µs |

¹ 8.2 µs when it is the first scenario measured in a process with tiered PGO on, 2.4–2.5 µs after other scenarios ran or
with `DOTNET_TieredPGO=0`. Unexplained; the path is long (expression tree, statement, SQL rendering per hit) and the
statement plan cache replaces most of it.

## One hundred rows per call, against Dapper

| Scenario | Dapper | CL.Data | Ratio (time / bytes) |
|---|---|---|---|
| Entity list, property types match the driver | 88.8 µs / 21.9 KB | 122.6 µs / 20.7 KB | 1.38 / 0.95 |
| Same, compiled query | | 116.9 µs / 17.2 KB | 1.32 / 0.78 |
| Entity list, 32-bit properties over 64-bit columns | 86.5 µs / 21.1 KB | 143.1 µs / 29.4 KB | 1.65 / 1.40 |
| `Select(...)` projection into a row type | 68.5 µs / 17.1 KB | 101.9 µs / 26.1 KB | 1.49 / 1.53 |
| Raw SQL into a row type | (same query) | 88.2 µs / 13.3 KB | 1.29 / 0.78 |

## Cache hits across threads (million hits per second)

| Path | 1 thread | 4 threads | 16 threads | 16 vs 1 |
|---|---|---|---|---|
| Result cache, compiled query | 1.29 | 4.50 | 4.06 | 3.1× |
| `MemoryCache<UInt128>.TryGet` alone | 23.4 | 17.1 | 17.0 | 0.7× |

The store gets slower with more threads (one lock, and every hit writes shared state), which is the gate for replacing
its internals: below 4× its one-thread rate at 16 threads.
