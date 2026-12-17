
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using QueryTranslationDemo.Data;
using QueryTranslationDemo.Experiments;
var databasePath = Path.GetFullPath("quotes.db");

var options = new DbContextOptionsBuilder<QuotesDbContext>()
    .UseSqlite($"Data Source={databasePath}")
    .LogTo(Console.WriteLine, LogLevel.Information)
    .EnableSensitiveDataLogging()
    .Options;

using var context = new QuotesDbContext(options);

// Create database and table if they don't exist
context.Database.EnsureCreated();

// Insert sample data
DataSeeder.Seed(context);
await QueryExperiments.OriginalQuery(context);
await QueryExperiments.ProjectedQuery(context);
QueryExperiments.AccidentalClientEvaluation(context);

await QueryExperiments.FixedServerSideQuery(context);



Console.WriteLine($"Database path: {databasePath}");
Console.WriteLine($"Total quotes: {context.Quotes.Count()}");
