
using BenchmarkDotNet.Running;
using ChangeTrackerDemo.Data;
using ChangeTrackerDemo.Benchmarks;
using Microsoft.EntityFrameworkCore;
using ChangeTrackerDemo.Experiments;
var databasePath = Path.GetFullPath("quotes.db");

Environment.SetEnvironmentVariable(
    "QUOTES_DB_PATH",
    databasePath
);

var options = new DbContextOptionsBuilder<QuotesDbContext>()
    .UseSqlite($"Data Source={databasePath}")
    .Options;

using (var context = new QuotesDbContext(options))
{
    context.Database.EnsureCreated();

    DataSeeder.Seed(context);

    Console.WriteLine(
        $"Database path: {databasePath}");

    Console.WriteLine(
        $"Total quotes: {context.Quotes.Count()}");
}

Console.WriteLine("\n--- Identity Resolution Demo ---");

await IdentityResolutionDemo.Run(options);

BenchmarkRunner.Run<TrackingBenchmark>();
