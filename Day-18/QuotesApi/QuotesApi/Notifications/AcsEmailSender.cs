using Azure;
using Azure.Communication.Email;
using Microsoft.Extensions.Options;
using QuotesApi.Configuration;

namespace QuotesApi.Notifications;

/// <summary>
/// Email:Provider = Acs. Sends through Azure Communication Services Email.
/// The EmailClient is built with a TokenCredential (Microsoft Entra), not a
/// connection string, so no access key exists in configuration.
/// WaitUntil.Started: returns as soon as ACS has accepted the message and
/// given it an operation id; delivery then continues on Azure's side.
/// </summary>
public sealed class AcsEmailSender : IEmailSender
{
    private readonly EmailClient _client;
    private readonly EmailOptions _options;

    public AcsEmailSender(EmailClient client, IOptions<EmailOptions> options)
    {
        _client = client;
        _options = options.Value;
    }

    public async Task<EmailSendResult> SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        var content = new EmailContent(message.Subject)
        {
            Html = message.HtmlBody,
            PlainText = message.PlainTextBody
        };

        var email = new Azure.Communication.Email.EmailMessage(
            senderAddress: _options.SenderAddress!,
            recipientAddress: message.To,
            content: content);

        var operation = await _client.SendAsync(WaitUntil.Started, email, cancellationToken);

        return new EmailSendResult(operation.Id);
    }
}
