using QuotesApi.Common;

namespace QuotesApi.Collections.Commands;

/// <summary>
/// The failure results shared by the collection command handlers. The titles
/// and messages are the same ones the endpoints returned before Day 12, so the
/// ProblemDetails bodies do not change.
/// </summary>
internal static class CollectionErrors
{
    public const string RuleViolatedTitle = "Collection rule violated.";
    public const string CollectionNotFoundTitle = "Collection not found.";
    public const string QuoteNotFoundTitle = "Quote not found.";
    public const string QuoteNotInCollectionTitle = "Quote not in collection.";

    public static CommandResult CollectionNotFound(int collectionId) =>
        CommandResult.NotFound(
            CollectionNotFoundTitle,
            $"Collection {collectionId} does not exist.");

    public static CommandResult QuoteNotFound(int quoteId) =>
        CommandResult.NotFound(
            QuoteNotFoundTitle,
            $"Quote {quoteId} does not exist.");
}
