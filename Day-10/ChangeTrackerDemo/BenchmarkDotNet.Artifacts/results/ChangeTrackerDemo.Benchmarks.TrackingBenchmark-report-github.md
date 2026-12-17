```

BenchmarkDotNet v0.14.0, Windows 11 (10.0.26300.9974)
Unknown processor
.NET SDK 10.0.404
  [Host]     : .NET 10.0.15 (10.0.1526.53008), X64 RyuJIT AVX-512F+CD+BW+DQ+VL+VBMI
  DefaultJob : .NET 10.0.15 (10.0.1526.53008), X64 RyuJIT AVX-512F+CD+BW+DQ+VL+VBMI


```
| Method          | Mean     | Error    | StdDev   | Median   | Ratio | RatioSD | Gen0      | Gen1     | Gen2     | Allocated | Alloc Ratio |
|---------------- |---------:|---------:|---------:|---------:|------:|--------:|----------:|---------:|---------:|----------:|------------:|
| TrackingQuery   | 27.90 ms | 0.868 ms | 2.546 ms | 27.01 ms |  1.01 |    0.13 | 1468.7500 | 968.7500 | 468.7500 |   9.12 MB |        1.00 |
| NoTrackingQuery | 11.68 ms | 0.233 ms | 0.414 ms | 11.68 ms |  0.42 |    0.04 |  656.2500 | 343.7500 | 140.6250 |   3.81 MB |        0.42 |
