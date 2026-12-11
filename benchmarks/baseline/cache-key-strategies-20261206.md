# Query result-cache measurements

Local SaaS ticket fixture, AMD Ryzen 9 9950X, Windows x64, .NET 11.0.0, AES-NI enabled.
Three processes each recorded eleven rotated batches of 1,000 successful reads per case after a four-second warm-up.
Times below are medians of the three per-process medians. Bytes are per operation on the calling thread.
Every measured native batch recorded 1,000 hits and zero SQL commands.
The exact-key baseline uses the same ticket in an application MemoryCache; its fresh case copies all ten properties.
The 128-ID list uses the command strategy. These are warm reads on a developer machine.
Other provider checks were running during part of the experiment.

| Algorithm / strategy / instance policy | MySQL ns/hit | SQL Server ns/hit | B/hit |
|---|---:|---:|---:|
| Exact shared | 42 | 40 | 24 |
| Exact copied | 51 | 46 | 96 |
| XxHash128 / Command / fresh | 404 | 360 | 352 |
| XxHash128 / Command / shared | 240 | 274 | 280 |
| XxHash128 / CompiledArguments / fresh | 297 | 345 | 280 |
| XxHash128 / CompiledArguments / shared | 183 | 212 | 208 |
| IN-128 / XxHash128 | 6164 | 5896 | 9536 |
| XxHash3_64 / Command / fresh | 430 | 420 | 352 |
| XxHash3_64 / Command / shared | 329 | 255 | 280 |
| XxHash3_64 / CompiledArguments / fresh | 343 | 312 | 280 |
| XxHash3_64 / CompiledArguments / shared | 201 | 179 | 208 |
| IN-128 / XxHash3_64 | 6525 | 6403 | 9536 |
| Sha256 / Command / fresh | 768 | 709 | 352 |
| Sha256 / Command / shared | 512 | 472 | 280 |
| Sha256 / CompiledArguments / fresh | 641 | 490 | 280 |
| Sha256 / CompiledArguments / shared | 449 | 354 | 208 |
| IN-128 / Sha256 | 6899 | 6832 | 9536 |
| MeowHash128 / Command / fresh | 461 | 488 | 352 |
| MeowHash128 / Command / shared | 309 | 330 | 280 |
| MeowHash128 / CompiledArguments / fresh | 362 | 361 | 280 |
| MeowHash128 / CompiledArguments / shared | 263 | 240 | 208 |
| IN-128 / MeowHash128 | 6213 | 6250 | 9536 |

For shared XXH128 hits, all three processes measured an improvement on both providers. Fresh-object timings varied more.
The compiled path saved 72 B/hit in both modes. The application baseline skips compiled-plan lookup, result-cache policy
handling and CL.Data materialization.

## Digest and key construction

Run `dotnet run -c Release --project benchmarks/Data.Benchmarks -- --cache-hashes` for the quick profile or use BenchmarkDotNet
with `--filter '*CacheHashBenchmarks*'`. The quick profile reports seven measured batches of 50,000 calls after two warm-ups.
The input for encoding is one binary parameter plus a fixed identity. The encoding column includes copying verification
bytes into a temporary buffer for XXH3-64. All measured cases reported zero managed bytes per call after warm-up.

| Algorithm | Input bytes | Digest ns/op | Encode and hash ns/op |
|---|---:|---:|---:|
| XxHash128 | 8 | 73.6 | 177.4 |
| XxHash3_64 | 8 | 2.5 | 159.1 |
| Sha256 | 8 | 236.1 | 177.4 |
| MeowHash128 | 8 | 83.5 | 104.6 |
| XxHash128 | 32 | 99.2 | 150.1 |
| XxHash3_64 | 32 | 33.0 | 49.6 |
| Sha256 | 32 | 160.4 | 177.1 |
| MeowHash128 | 32 | 143.3 | 167.4 |
| XxHash128 | 256 | 241.7 | 237.5 |
| XxHash3_64 | 256 | 28.9 | 77.7 |
| Sha256 | 256 | 284.4 | 303.4 |
| MeowHash128 | 256 | 104.3 | 132.4 |
| XxHash128 | 4096 | 107.8 | 186.4 |
| XxHash3_64 | 4096 | 98.3 | 364.4 |
| Sha256 | 4096 | 2346.6 | 2723.0 |
| MeowHash128 | 4096 | 1033.2 | 972.7 |
