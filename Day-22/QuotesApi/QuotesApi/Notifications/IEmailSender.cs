namespace QuotesApi.Notifications;

public sealed record EmailMessage(
    string To,
    string Subject,
    string HtmlBody,
    string PlainTextBody);

/// <param name="ProviderMessageId">Id the provider gave the accepted message, if any.</param>
public sealed record EmailSendResult(string? ProviderMessageId);

/// <summary>
/// Sends one email. Throws when the provider did not accept it; the worker
/// then retries the outbox row with backoff.
/// </summary>
public interface IEmailSender
{
    Task<EmailSendResult> SendAsync(EmailMessage message, CancellationToken cancellationToken);
}
