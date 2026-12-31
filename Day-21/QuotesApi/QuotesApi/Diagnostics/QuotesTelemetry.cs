using System.Diagnostics;

namespace QuotesApi.Diagnostics;

/// <summary>
/// Single ActivitySource for the application's custom spans, plus the span
/// and tag names they use. Span names are low-cardinality (no ids); custom
/// tags use the "quotes." prefix. Tags must never contain emails, passwords,
/// tokens or token hashes.
/// </summary>
public static class QuotesTelemetry
{
    public const string ActivitySourceName = "QuotesApi";

    public static readonly ActivitySource ActivitySource = new(
        ActivitySourceName,
        typeof(QuotesTelemetry).Assembly.GetName().Version?.ToString());

    public static class Spans
    {
        public const string AuthAuthenticate = "auth.authenticate";
        public const string RefreshTokenRotate = "refresh_token.rotate";
        public const string QuoteDelete = "quote.delete";
        public const string ComputeRecommendations = "compute-recommendations";
        // Day 19: one span per outbox row published, one per message a consumer handles.
        public const string OutboxPublish = "outbox.publish";
        public const string MessageHandle = "message.handle";
    }

    public static class Tags
    {
        public const string AuthOutcome = "quotes.auth.outcome";
        public const string RefreshTokenOutcome = "quotes.refresh_token.outcome";
        public const string QuoteId = "quotes.quote.id";
        public const string QuoteDeleteOutcome = "quotes.quote.delete.outcome";
        // Internal numeric user id from the token; never an email.
        public const string UserId = "user.id";
        public const string RecommendationCount = "quotes.recommendations.count";
        public const string RecommendationExternal = "quotes.recommendations.external";
        public const string RecommendationOutcome = "quotes.recommendations.outcome";
        // Day 19 messaging (OpenTelemetry messaging names where one exists).
        public const string MessageId = "messaging.message.id";
        public const string MessageType = "quotes.message.type";
        public const string Consumer = "messaging.consumer.group.name";
        public const string DeliveryCount = "messaging.servicebus.message.delivery_count";
        // Completed | Duplicate | Retry | DeadLetter
        public const string MessageOutcome = "quotes.message.outcome";
        public const string OutboxAttempt = "quotes.outbox.attempt";
        // published | retry | failed
        public const string OutboxOutcome = "quotes.outbox.outcome";
    }

    /// <summary>Marks the span as failed and records the exception event.</summary>
    public static void RecordFailure(Activity? activity, Exception exception)
    {
        if (activity is null)
            return;

        activity.SetStatus(ActivityStatusCode.Error, exception.GetType().Name);
        activity.AddException(exception);
    }
}
