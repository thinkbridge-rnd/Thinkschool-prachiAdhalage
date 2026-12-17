
using QueryTranslationDemo.Models;

namespace QueryTranslationDemo.Data;

public static class DataSeeder
{
    public static void Seed(QuotesDbContext context)
    {
        if (context.Quotes.Any())
        {
            Console.WriteLine("Quotes already exist. Skipping seeding.");
            return;
        }

        var quotes = Enumerable.Range(1, 10_000)
            .Select(i => new Quote
            {
                Author = $"Author {i}",
                Text = $"This is sample quote number {i}."
            })
            .ToList();

        context.Quotes.AddRange(quotes);
        context.SaveChanges();

        Console.WriteLine($"Inserted {quotes.Count} quotes.");
    }
}
