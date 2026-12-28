using QuotesApi.Models;

namespace QuotesApi.Notifications;

public enum QuoteNotificationStatus
{
    /// <summary>Waiting to be sent (first try, or a retry after a failure).</summary>
    Pending,
    /// <summary>Claimed by a worker; LockedUntil says when the claim expires.</summary>
    Processing,
    /// <summary>Accepted by the email provider.</summary>
    Sent,
    /// <summary>Gave up after MaxAttempts failures.</summary>
    Failed
}

/// <summary>
/// Day 18 outbox row: "send the owner an email about this new quote".
/// Saved in the same SaveChanges (one database transaction) as the quote, so
/// a quote is never saved without its notification, and the notification is
/// never sent for a quote that was rolled back. QuoteNotificationWorker
/// drains the table in the background, after the request has returned.
/// The email body is built when it is sent, from the quote it points to.
/// </summary>
public class QuoteNotification
{
    public const int MaxRecipientLength = 320; // RFC 5321 address limit
    public const int MaxErrorLength = 1000;

    public int Id { get; private set; }

    public int QuoteId { get; private set; }

    // Navigation only from this side: Quote knows nothing about notifications,
    // so its JSON shape is unchanged. Lets EF insert the quote first and fill
    // QuoteId in the same SaveChanges.
    public Quote Quote { get; private set; } = null!;

    public string Recipient { get; private set; } = string.Empty;

    public QuoteNotificationStatus Status { get; private set; }

    public int Attempts { get; private set; }

    public DateTime CreatedAt { get; private set; }

    /// <summary>A Pending row is not picked up before this time (retry backoff).</summary>
    public DateTime NextAttemptAt { get; private set; }

    /// <summary>A Processing row whose claim expired (worker crashed) is picked up again.</summary>
    public DateTime? LockedUntil { get; private set; }

    public DateTime? SentAt { get; private set; }

    /// <summary>Id the email provider returned (ACS operation id).</summary>
    public string? ProviderMessageId { get; private set; }

    public string? LastError { get; private set; }

    private QuoteNotification() { }

    public static QuoteNotification ForNewQuote(Quote quote, string recipient, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(quote);
        ArgumentException.ThrowIfNullOrWhiteSpace(recipient);

        return new QuoteNotification
        {
            Quote = quote,
            Recipient = recipient.Trim(),
            Status = QuoteNotificationStatus.Pending,
            CreatedAt = now.UtcDateTime,
            NextAttemptAt = now.UtcDateTime
        };
    }

    public void MarkSent(DateTimeOffset now, string? providerMessageId)
    {
        Attempts++;
        Status = QuoteNotificationStatus.Sent;
        SentAt = now.UtcDateTime;
        LockedUntil = null;
        ProviderMessageId = providerMessageId;
        LastError = null;
    }

    /// <summary>
    /// Records a failed attempt: back to Pending with exponential backoff
    /// (retryBaseDelay * 2^(attempt-1)), or Failed once maxAttempts is reached.
    /// </summary>
    public void RecordFailure(string error, DateTimeOffset now, int maxAttempts, TimeSpan retryBaseDelay)
    {
        Attempts++;
        LockedUntil = null;
        LastError = error.Length <= MaxErrorLength ? error : error[..MaxErrorLength];

        if (Attempts >= maxAttempts)
        {
            Status = QuoteNotificationStatus.Failed;
            return;
        }

        Status = QuoteNotificationStatus.Pending;
        NextAttemptAt = now.UtcDateTime + retryBaseDelay * Math.Pow(2, Attempts - 1);
    }
}
