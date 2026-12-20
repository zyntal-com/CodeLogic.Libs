# CL.Storage public URLs (2026-12-20)

`benchmarks/Storage.Benchmarks`, BenchmarkDotNet 0.15.8 in-process, 3 warm-up + 10 measured iterations,
`MemoryDiagnoser`, .NET 11 on a Windows 11 workstation. 1,000 paths of the form `m/<guid>-<n>.webp` on a
connection with `BaseUrl` `https://r3.example.test`, prefix `uploads`, 6-hour window, 12-hour lifetime.

```bash
dotnet run -c Release --project benchmarks/Storage.Benchmarks -- --filter *PublicUrl*
```

| Scenario (1,000 URLs) | Mean | Allocated |
|---|---:|---:|
| CloudflareHmac: sign one by one | 0.82 ms | 1.76 MB |
| CloudflareHmac: sign as a batch | 0.85 ms | 1.79 MB |
| Hmac v1: sign one by one | 0.88 ms | 2.15 MB |
| CloudflareHmac: verify | 1.26 ms | 1.82 MB |

About 0.8 µs per signed URL: one `HMACSHA256.HashData` over a stack buffer, plus path validation
(`StoragePath.Normalize`) and building the URL string. Dropping a second whole-path encoding pass (used only
to find unpaired surrogates) took signing from 0.99 ms / 2.19 MB to the numbers above.
