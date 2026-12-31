using System.Net;
using Microsoft.Extensions.Options;
using QuotesApi.Configuration;
using QuotesApi.Messaging;

namespace QuotesApi.Notifications;

/// <summary>
/// Builds the "new quote added" email. Author and text come from users, so
/// they are HTML-encoded: a quote containing &lt;script&gt; or a link shows as
/// plain text in the email instead of becoming markup.
/// Day 19: built from the QuoteCreated event (the quote as it was when it was
/// added), not from a database row, so the consumer needs no extra query.
/// </summary>
public sealed class QuoteNotificationEmailFactory
{
    private readonly EmailOptions _options;

    public QuoteNotificationEmailFactory(IOptions<EmailOptions> options) => _options = options.Value;

    public EmailMessage Create(string recipient, QuoteCreatedV1 quote)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(recipient);
        ArgumentNullException.ThrowIfNull(quote);

        var createdAt = quote.CreatedAt.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'");
        var id = quote.QuoteId;

        var subject = $"New quote added (#{id})";

        var author = WebUtility.HtmlEncode(quote.Author);
        var text = WebUtility.HtmlEncode(quote.Text);
        var link = string.IsNullOrWhiteSpace(_options.AppBaseUrl)
            ? string.Empty
            : $"<p><a href=\"{WebUtility.HtmlEncode(_options.AppBaseUrl.TrimEnd('/'))}/quotes/{id}\">View it in Quotes</a></p>";

        var html =
            "<!DOCTYPE html><html><body style=\"font-family:Segoe UI,Arial,sans-serif;color:#1f2937\">" +
            "<h2 style=\"margin:0 0 12px\">Your quote was added</h2>" +
            $"<blockquote style=\"margin:0 0 12px;padding:8px 12px;border-left:4px solid #2563eb\">“{text}”<br><strong>— {author}</strong></blockquote>" +
            $"<p style=\"color:#6b7280\">Quote #{id}, added {createdAt}.</p>" +
            link +
            "<p style=\"color:#6b7280;font-size:12px\">You get this email because you added a quote in the Quotes app.</p>" +
            "</body></html>";

        var plain =
            $"Your quote was added.\n\n\"{quote.Text}\"\n- {quote.Author}\n\nQuote #{id}, added {createdAt}.\n";

        return new EmailMessage(recipient.Trim(), subject, html, plain);
    }
}
