# SQLite CPU numbers after the cache and read-path rewrite (2026-12-06)

Same machine, data and commands as [the numbers from before it](sqlite-before-cache-rewrite-20261206.md): AMD Ryzen 9
9950X, Windows 11, .NET 11.0.0, local SQLite file, 1,000 seeded rows. Allocations are from BenchmarkDotNet
(`--check-budgets`), times from the quick profiler (good to roughly ±10%).

## Result-cache hits (nothing reaches the database)

| Scenario | Before | After |
|---|---|---|
| `Query().Where().WithCache().FirstOrDefaultAsync()` | 2,864 B / 2.4 µs | 1,584 B / 1.2 µs ¹ |
| Compiled query with `WithCache` | 680 B / 0.8–1.0 µs | 408 B / 0.5 µs |
| Same with `CachePolicy.ShareInstances` | n/a | 280 B / 0.2 µs |
| `Repository.GetByIdAsync` on the entity cache | 720 B / 0.9–1.1 µs | 320 B / 0.5 µs |

¹ Still 2.7–3.8 µs when it is the first scenario measured in a process with tiered PGO on (`DOTNET_TieredPGO=0`: 1.6 µs,
`DOTNET_ReadyToRun=0`: 1.1 µs). What remains is building the lambda's expression tree, which only a compiled query avoids.

## One hundred rows per call, against Dapper

| Scenario | Dapper | CL.Data before | CL.Data after | Ratio after (time / bytes) |
|---|---|---|---|---|
| Entity list, property types match the driver | 81 µs / 21.9 KB | 122.6 µs / 20.7 KB | 91 µs / 19.0 KB | 1.12 / 0.87 |
| Same, compiled query | | 116.9 µs / 17.2 KB | 92 µs / 17.2 KB | 1.10 / 0.79 |
| Entity list, 32-bit properties over 64-bit columns | 82 µs / 21.1 KB | 143.1 µs / 29.4 KB | 92 µs / 18.3 KB | 1.15 / 0.87 |
| `Select(...)` projection into a row type | 61–67 µs / 17.1 KB | 101.9 µs / 26.1 KB | 74 µs / 19.0 KB | 1.20 / 1.11 |
| Raw SQL into a row type | (same query) | 88.2 µs / 13.3 KB | 71 µs / 13.3 KB | 1.10 / 0.78 |

Ratios are BenchmarkDotNet's. What is left of the time gap: about 3.5 µs of fixed cost per query (pipeline, pooled
connection, telemetry) and one `GetFieldType` call per value-typed column. SQLite reports a column's type per value, so
it cannot be decided once per result the way it can for the other providers.

## Cache hits across threads (million hits per second)

| Path | 1 thread | 4 threads | 16 threads | 16 vs 1 |
|---|---|---|---|---|
| Result cache, compiled query, before | 1.29 | 4.50 | 4.06 | 3.1× |
| Result cache, compiled query, after | 2.22 | 8.53 | 27.1 | 12.2× |
| Store `TryGet` alone, before | 23.4 | 17.1 | 17.0 | 0.7× |
| Store `TryGet` alone, after | 107 | 305 | 520 | 4.9× |
