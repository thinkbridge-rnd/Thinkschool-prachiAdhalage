using System.Text.Json;

namespace QuotesApi.Messaging;

/// <summary>
/// Reads a QuoteCreatedV1 from a message, or says why it is poison. A message
/// that fails here can never succeed, however often it is retried, so the
/// handlers dead-letter it at once instead of abandoning it.
/// </summary>
public static class QuoteCreatedReader
{
    public static bool TryRead(
        InboundMessage message,
        out QuoteCreatedV1 @event,
        out HandleResult deadLetter)
    {
        @event = null!;
        deadLetter = null!;

        if (!string.Equals(message.Subject, MessageTypes.QuoteCreated, StringComparison.Ordinal))
        {
            deadLetter = HandleResult.DeadLetter(
                DeadLetterReasons.UnsupportedMessageType,
                $"Subject '{message.Subject ?? "(none)"}' is not {MessageTypes.QuoteCreated}.");
            return false;
        }

        QuoteCreatedV1? parsed;
        try
        {
            parsed = message.Body.ToObjectFromJson<QuoteCreatedV1>(MessageJson.Options);
        }
        catch (JsonException ex)
        {
            deadLetter = HandleResult.DeadLetter(DeadLetterReasons.InvalidPayload, Truncate($"Body is not a valid QuoteCreatedV1: {ex.Message}"));
            return false;
        }

        var problem = parsed switch
        {
            null => "Body is empty or null.",
            { QuoteId: <= 0 } => "quoteId must be a positive number.",
            { OwnerId: null or "" } => "ownerId is missing.",
            { Author: null or "" } => "author is missing.",
            { Text: null or "" } => "text is missing.",
            _ => null
        };

        if (problem is not null)
        {
            deadLetter = HandleResult.DeadLetter(DeadLetterReasons.InvalidPayload, problem);
            return false;
        }

        @event = parsed!;
        return true;
    }

    // Service Bus limits the dead-letter description; keep it short and readable.
    private static string Truncate(string value) => value.Length <= 400 ? value : value[..400];
}
