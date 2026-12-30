using System.Text.Json;

namespace QuotesApi.Messaging;

/// <summary>
/// Day 19 event contract: the facts about a new quote, not an instruction
/// ("send an email"). Every subscriber decides what to do with it.
/// V1: a breaking change becomes QuoteCreatedV2; messages already in the
/// subscriptions keep their V1 shape and still parse.
/// </summary>
public sealed record QuoteCreatedV1(
    Guid EventId,
    int QuoteId,
    string OwnerId,
    string Author,
    string Text,
    DateTimeOffset CreatedAt);

public static class MessageTypes
{
    /// <summary>Service Bus Subject (and outbox Type) of QuoteCreatedV1.</summary>
    public const string QuoteCreated = "QuoteCreated";
}

public static class MessageJson
{
    /// <summary>camelCase JSON, the same on the publisher and the consumers.</summary>
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);
}
