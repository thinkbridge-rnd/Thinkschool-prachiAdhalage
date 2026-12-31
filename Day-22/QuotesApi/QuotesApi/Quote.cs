using System.Text.Json.Serialization;
using QuotesApi.Common;
using QuotesApi.Messaging;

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

    // When the quote was created, always stored in UTC.
    // Nullable: quotes created before this column existed have no known time.
    public DateTime? CreatedAt { get; private set; }

    // Day 20: the events recorded for this quote in the transactional outbox
    // (EF Core one-to-many: Quote 1..* OutboxMessage, FK OutboxMessages.QuoteId).
    // Filled only when loaded with Include. Never part of the API response.
    private readonly List<OutboxMessage> _outboxMessages = [];

    [JsonIgnore]
    public IReadOnlyCollection<OutboxMessage> OutboxMessages => _outboxMessages;

    // Used by Create and by EF Core when loading from the database.
    private Quote(string author, string text, string ownerId, DateTime? createdAt)
{
    Author = author;
    Text = text;
    OwnerId = ownerId;
    CreatedAt = createdAt;
}

    // createdAt is a DateTimeOffset so it always carries its offset;
    // it is converted to UTC before being stored.
    public static Result<Quote> Create(
    string? author,
    string? text,
    string ownerId,
    DateTimeOffset createdAt)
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
    new Quote(trimmedAuthor, trimmedText, ownerId, createdAt.UtcDateTime));
    }

    // Day 19: an unsaved copy with the same values, for a retried insert
    // (the rolled-back attempt already gave this instance an Id).
    internal Quote CopyForRetry() => new(Author, Text, OwnerId, CreatedAt);

    // Soft delete only: quotes are never physically removed.
    public void Delete() => IsDeleted = true;
}
