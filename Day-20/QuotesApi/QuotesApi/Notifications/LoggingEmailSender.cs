namespace QuotesApi.Notifications;

/// <summary>
/// Email:Provider = Log. Sends nothing; logs the masked recipient and the
/// subject (never the body). Lets the outbox and the worker run end to end
/// without Azure.
/// </summary>
public sealed class LoggingEmailSender : IEmailSender
{
    private readonly ILogger<LoggingEmailSender> _logger;

    public LoggingEmailSender(ILogger<LoggingEmailSender> logger) => _logger = logger;

    public Task<EmailSendResult> SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        _logger.LogInformation(
            "Email provider is Log: not sending \"{Subject}\" to {Recipient}",
            message.Subject,
            EmailAddressMask.Mask(message.To));

        return Task.FromResult(new EmailSendResult($"log-{Guid.NewGuid():N}"));
    }
}
