using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using QuotesApi.Data;
using QuotesApi.Models;

namespace QuotesApi.Seed;

// One entry in quotes-seed.json. Everything is nullable so a bad file
// gives a clear error from Parse instead of a JSON exception.
public sealed record QuoteSeedEntry(
    string? Author,
    string? Text,
    string? CreatedAt,
    bool IsDeleted = false);

public sealed record QuoteSeedResult(int Added, int Skipped);

// Inserts historical quotes with fixed timestamps, so window-function
// queries (LAG, running counts) have real gaps between quotes.
// Quotes already in the database (same Author + Text, deleted or not) are
// skipped, so running it again adds nothing.
public static partial class QuoteSeeder
{
    public const string DefaultFilePath = "Seed/quotes-seed.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    // An explicit offset is required: without one, the time would depend
    // on the machine's time zone.
    [GeneratedRegex(@"(Z|[+-]\d{2}:\d{2})$", RegexOptions.IgnoreCase)]
    private static partial Regex ExplicitOffset();

    // Builds the quotes through Quote.Create, so seed data passes the same
    // rules as data from the API. Throws on the first invalid entry.
    public static IReadOnlyList<Quote> Parse(string json, string ownerId)
    {
        var entries = JsonSerializer.Deserialize<List<QuoteSeedEntry>>(json, JsonOptions)
            ?? throw new InvalidOperationException("Seed file is empty.");

        var quotes = new List<Quote>(entries.Count);

        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];

            if (string.IsNullOrWhiteSpace(entry.CreatedAt)
                || !ExplicitOffset().IsMatch(entry.CreatedAt.Trim())
                || !DateTimeOffset.TryParse(entry.CreatedAt, out var createdAt))
            {
                throw new InvalidOperationException(
                    $"Seed entry {i}: createdAt '{entry.CreatedAt}' must be an ISO-8601 time with 'Z' or an offset.");
            }

            var result = Quote.Create(entry.Author, entry.Text, ownerId, createdAt);

            if (!result.IsSuccess)
                throw new InvalidOperationException(
                    $"Seed entry {i} ({result.Error!.Field}): {result.Error.Message}");

            var quote = result.Value!;

            if (entry.IsDeleted)
                quote.Delete();

            quotes.Add(quote);
        }

        return quotes;
    }

    public static async Task<QuoteSeedResult> SeedAsync(
        QuotesDbContext db,
        string filePath,
        string ownerId,
        CancellationToken cancellationToken = default)
    {
        var json = await File.ReadAllTextAsync(filePath, cancellationToken);
        var quotes = Parse(json, ownerId);

        // IgnoreQueryFilters: a soft-deleted quote still counts as present.
        var existing = (await db.Quotes
                .IgnoreQueryFilters()
                .Select(q => new { q.Author, q.Text })
                .ToListAsync(cancellationToken))
            .Select(q => (q.Author, q.Text))
            .ToHashSet();

        var added = 0;

        foreach (var quote in quotes)
        {
            // HashSet.Add also drops duplicates inside the file itself.
            if (!existing.Add((quote.Author, quote.Text)))
                continue;

            db.Quotes.Add(quote);
            added++;
        }

        if (added > 0)
            await db.SaveChangesAsync(cancellationToken);

        return new QuoteSeedResult(added, quotes.Count - added);
    }
}
