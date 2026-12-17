
using Microsoft.EntityFrameworkCore;
using QueryTranslationDemo.Data;
using QueryTranslationDemo.Models;

namespace QueryTranslationDemo.Experiments;

public static class QueryExperiments
{
    public static async Task OriginalQuery(
        QuotesDbContext context)
    {
        Console.WriteLine("\n--- Original Query: Full Entities ---");

        var quotes = await context.Quotes
            .OrderBy(q => q.Id)
            .Take(5)
            .ToListAsync();

        Console.WriteLine($"Records retrieved: {quotes.Count}");
    }

    public static async Task ProjectedQuery(
        QuotesDbContext context)
    {
        Console.WriteLine("\n--- Projected Query: Selected Columns ---");

        var quotes = await context.Quotes
            .OrderBy(q => q.Id)
            .Take(5)
            .Select(q => new QuoteDto
            {
                Author = q.Author,
                Text = q.Text
            })
            .ToListAsync();

        Console.WriteLine($"Records retrieved: {quotes.Count}");
    }



private static bool IsSpecialAuthor(string author)
{
    return author.StartsWith("Author 1")
           && author.Length > 8;
}

public static void AccidentalClientEvaluation(
    QuotesDbContext context)
{
    Console.WriteLine("\n--- Accidental Client Evaluation ---");

    var quotes = context.Quotes
        .AsEnumerable()
        .Where(q => q.Author.StartsWith("Author 1")
                    && q.Author.Length > 8)
        .ToList();

    Console.WriteLine(
        $"Records retrieved after client filtering: {quotes.Count}");
}


public static async Task FixedServerSideQuery(
    QuotesDbContext context)
{
    var quotes = await context.Quotes
        .Where(q => q.Author.StartsWith("Author 1")
                    && q.Author.Length > 8)
        .Select(q => new QuoteDto
        {
            Author = q.Author,
            Text = q.Text
        })
        .ToListAsync();

    Console.WriteLine(
        $"Records retrieved after server filtering: {quotes.Count}");
}
}
