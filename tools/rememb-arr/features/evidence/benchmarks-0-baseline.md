```

BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10251)
Intel Core Ultra 9 275HX 2.70GHz, 1 CPU, 24 logical and 24 physical cores
.NET SDK 9.0.321
  [Host] : .NET 9.0.23 (9.0.23, 9.0.2326.52216), X64 RyuJIT x86-64-v3

Toolchain=InProcessEmitToolchain  

```
| Method     | Records | Mean       | Error     | StdDev    | Median     | Gen0     | Gen1     | Allocated  |
|----------- |-------- |-----------:|----------:|----------:|-----------:|---------:|---------:|-----------:|
| **PatchAandC** | **1**       | **2,823.1 μs** | **192.67 μs** | **543.43 μs** | **2,575.1 μs** |        **-** |        **-** |   **43.93 KB** |
| GetOne     | 1       |   509.6 μs |   9.91 μs |  26.11 μs |   508.8 μs |   0.9766 |        - |    29.2 KB |
| ListTen    | 1       |   520.1 μs |  10.45 μs |  29.81 μs |   518.0 μs |   1.4648 |        - |   32.98 KB |
| **PatchAandC** | **100**     | **3,212.9 μs** | **177.78 μs** | **510.07 μs** | **3,050.8 μs** |  **15.6250** |        **-** |  **293.98 KB** |
| GetOne     | 100     |   713.1 μs |  14.23 μs |  28.74 μs |   716.9 μs |  14.6484 |   3.9063 |  279.24 KB |
| ListTen    | 100     | 1,004.8 μs |  30.22 μs |  87.66 μs |   987.4 μs |  34.1797 |  10.7422 |     639 KB |
| **PatchAandC** | **1000**    | **4,760.6 μs** |  **91.68 μs** | **115.95 μs** | **4,745.3 μs** | **125.0000** | **109.3750** |  **2571.3 KB** |
| GetOne     | 1000    | 2,832.8 μs |  58.80 μs | 171.51 μs | 2,827.5 μs | 125.0000 | 109.3750 | 2556.63 KB |
| ListTen    | 1000    | 5,359.6 μs | 168.13 μs | 482.39 μs | 5,403.5 μs | 296.8750 | 265.6250 |  5897.8 KB |
```

BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10251)
Intel Core Ultra 9 275HX 2.70GHz, 1 CPU, 24 logical and 24 physical cores
.NET SDK 9.0.321
  [Host] : .NET 9.0.23 (9.0.23, 9.0.2326.52216), X64 RyuJIT x86-64-v3

Toolchain=InProcessEmitToolchain  

```
| Method           | Mean     | Error     | StdDev    | Ratio | RatioSD | Gen0   | Allocated | Alloc Ratio |
|----------------- |---------:|----------:|----------:|------:|--------:|-------:|----------:|------------:|
| PreparedEachTime | 4.110 μs | 0.0813 μs | 0.1241 μs |  1.00 |    0.04 | 0.0916 |    1864 B |        1.00 |
| PreparedOnce     | 1.542 μs | 0.0504 μs | 0.1487 μs |  0.38 |    0.04 | 0.0324 |     616 B |        0.33 |
