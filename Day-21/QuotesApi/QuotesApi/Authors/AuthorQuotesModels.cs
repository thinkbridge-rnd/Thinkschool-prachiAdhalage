namespace QuotesApi.Authors;

// Response shape of GET /api/authors/quotes (unchanged since Day 11).
public sealed record AuthorQuoteItem(int Id, string Text);

public sealed record AuthorWithQuotes(string Author, int QuoteCount, IReadOnlyList<AuthorQuoteItem> Quotes);

/// <summary>
/// One flat row as it comes back from the database: a quote with its author.
/// Both readers (EF and Dapper) produce these rows, sorted by Author, Id.
/// A class with init properties (not a positional record) so Dapper maps by
/// property name and converts types: SQLite returns Id as Int64, and Dapper's
/// constructor mapping would reject that for an int parameter.
/// </summary>
public sealed class AuthorQuoteRow
{
    public string Author { get; init; } = string.Empty;
    public int Id { get; init; }
    public string Text { get; init; } = string.Empty;
}

public static class AuthorQuotesGrouping
{
    /// <summary>
    /// Groups rows already sorted by Author, Id into the response shape.
    /// GroupBy keeps first-seen order, so the author order from SQL is preserved.
    /// </summary>
    public static IReadOnlyList<AuthorWithQuotes> Group(IEnumerable<AuthorQuoteRow> rows) =>
        rows
            .GroupBy(row => row.Author)
            .Select(group =>
            {
                var quotes = group
                    .Select(row => new AuthorQuoteItem(row.Id, row.Text))
                    .ToList();

                return new AuthorWithQuotes(group.Key, quotes.Count, quotes);
            })
            .ToList();
}
