using QuotesApi.Common;

namespace QuotesApi.Models;

public class Quote
{
    public const int MaxAuthorLength = 200;
    public const int MaxTextLength = 1000;

    public int Id { get; private set; }
    public string OwnerId { get; private set; }
    public string Author { get; private set; }

    // Immutable after creation: no method changes it.
    public string Text { get; private set; }

    public bool IsDeleted { get; private set; }

    // Used by Create and by EF Core when loading from the database.
    private Quote(string author, string text, string ownerId)
{
    Author = author;
    Text = text;
    OwnerId = ownerId;
}

    public static Result<Quote> Create(
    string? author,
    string? text,
    string ownerId)
    {
        var trimmedAuthor = author?.Trim() ?? string.Empty;
        var trimmedText = text?.Trim() ?? string.Empty;

        if (trimmedAuthor.Length is < 1 or > MaxAuthorLength)
            return Result<Quote>.Failure(new DomainError(
                "author",
                $"Author must be between 1 and {MaxAuthorLength} characters."));

        if (trimmedText.Length is < 1 or > MaxTextLength)
            return Result<Quote>.Failure(new DomainError(
                "text",
                $"Quote text must be between 1 and {MaxTextLength} characters."));

        return Result<Quote>.Success(
    new Quote(trimmedAuthor, trimmedText, ownerId));
    }

    // Soft delete only: quotes are never physically removed.
    public void Delete() => IsDeleted = true;
}
