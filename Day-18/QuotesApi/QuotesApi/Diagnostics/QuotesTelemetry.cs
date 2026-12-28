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
        // Day 18: one span per outbox row the background worker sends.
        public const string QuoteNotificationSend = "quote_notification.send";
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
        public const string NotificationId = "quotes.notification.id";
        public const string NotificationAttempt = "quotes.notification.attempt";
        // sent | retry | failed
        public const string NotificationOutcome = "quotes.notification.outcome";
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
