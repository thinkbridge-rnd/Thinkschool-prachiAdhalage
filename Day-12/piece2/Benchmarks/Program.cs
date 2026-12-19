using BenchmarkDotNet.Running;
using Benchmarks;

// Day 12: EF Core vs Dapper on GET /api/authors/quotes.
//
// Run from Day-12/Benchmarks (PowerShell), Release only:
//   $env:QUOTES_BENCH_CONNECTION = "Server=localhost,1433;Database=QuotesDb_Day11_Fix;User Id=sa;Password=<sa password>;TrustServerCertificate=True"
//   dotnet run -c Release
//
// The connection string contains a password, so it comes from an environment
// variable and is never stored in a file. Results are written to
// BenchmarkDotNet.Artifacts/results.
BenchmarkRunner.Run<AuthorQuotesBenchmark>(args: args);
