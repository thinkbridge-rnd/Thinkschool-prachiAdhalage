using FluentAssertions;
using Microsoft.Extensions.Options;
using QuotesApi.Configuration;
using QuotesApi.Models;
using QuotesApi.Notifications;

namespace Quotes.Tests.Unit.Notifications;

public class QuoteNotificationTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 10, 0, 0, TimeSpan.Zero);

    private static Quote NewQuote(string author = "Author", string text = "Text") =>
        Quote.Create(author, text, "1", Now).Value!;

    [Fact]
    public void ForNewQuote_IsPendingAndDueImmediately()
    {
        var n = QuoteNotification.ForNewQuote(NewQuote(), "  owner@example.com ", Now);

        n.Status.Should().Be(QuoteNotificationStatus.Pending);
        n.Recipient.Should().Be("owner@example.com");
        n.Attempts.Should().Be(0);
        n.NextAttemptAt.Should().Be(Now.UtcDateTime);
    }

    [Fact]
    public void RecordFailure_BacksOffExponentially_ThenFails()
    {
        var n = QuoteNotification.ForNewQuote(NewQuote(), "owner@example.com", Now);
        var baseDelay = TimeSpan.FromSeconds(30);

        n.RecordFailure("boom", Now, maxAttempts: 3, baseDelay);
        n.Status.Should().Be(QuoteNotificationStatus.Pending);
        n.NextAttemptAt.Should().Be(Now.UtcDateTime + TimeSpan.FromSeconds(30));

        n.RecordFailure("boom", Now, maxAttempts: 3, baseDelay);
        n.NextAttemptAt.Should().Be(Now.UtcDateTime + TimeSpan.FromSeconds(60));

        n.RecordFailure("boom", Now, maxAttempts: 3, baseDelay);
        n.Status.Should().Be(QuoteNotificationStatus.Failed);
        n.Attempts.Should().Be(3);
        n.LastError.Should().Be("boom");
    }

    [Fact]
    public void RecordFailure_TruncatesLongErrors()
    {
        var n = QuoteNotification.ForNewQuote(NewQuote(), "owner@example.com", Now);

        n.RecordFailure(new string('x', 5000), Now, 5, TimeSpan.FromSeconds(1));

        n.LastError!.Length.Should().Be(QuoteNotification.MaxErrorLength);
    }

    [Fact]
    public void MarkSent_RecordsProviderIdAndClearsError()
    {
        var n = QuoteNotification.ForNewQuote(NewQuote(), "owner@example.com", Now);
        n.RecordFailure("boom", Now, 5, TimeSpan.FromSeconds(1));

        n.MarkSent(Now.AddMinutes(1), "op-1");

        n.Status.Should().Be(QuoteNotificationStatus.Sent);
        n.Attempts.Should().Be(2);
        n.SentAt.Should().Be(Now.AddMinutes(1).UtcDateTime);
        n.ProviderMessageId.Should().Be("op-1");
        n.LastError.Should().BeNull();
        n.LockedUntil.Should().BeNull();
    }

    [Theory]
    [InlineData("prachi@gmail.com", "p***@gmail.com")]
    [InlineData("a@b.c", "a***@b.c")]
    [InlineData("not-an-email", "***")]
    [InlineData("", "(none)")]
    [InlineData(null, "(none)")]
    public void EmailAddressMask_HidesTheLocalPart(string? input, string expected) =>
        EmailAddressMask.Mask(input).Should().Be(expected);

    [Fact]
    public void EmailFactory_HtmlEncodesAuthorAndText()
    {
        var factory = new QuoteNotificationEmailFactory(Options.Create(new EmailOptions()));
        var quote = NewQuote("<b>Eve</b>", "<script>alert(1)</script> & more");
        var n = QuoteNotification.ForNewQuote(quote, "owner@example.com", Now);

        var email = factory.Create(n, quote);

        email.To.Should().Be("owner@example.com");
        email.HtmlBody.Should().NotContain("<script>").And.NotContain("<b>Eve</b>");
        email.HtmlBody.Should().Contain("&lt;script&gt;alert(1)&lt;/script&gt; &amp; more");
        email.HtmlBody.Should().Contain("&lt;b&gt;Eve&lt;/b&gt;");
        email.PlainTextBody.Should().Contain("<script>alert(1)</script>", "plain text is never rendered as HTML");
    }

    [Fact]
    public void EmailFactory_AddsLinkOnlyWhenAppBaseUrlIsSet()
    {
        var quote = NewQuote();
        var n = QuoteNotification.ForNewQuote(quote, "owner@example.com", Now);

        new QuoteNotificationEmailFactory(Options.Create(new EmailOptions()))
            .Create(n, quote).HtmlBody.Should().NotContain("<a ");

        new QuoteNotificationEmailFactory(Options.Create(new EmailOptions { AppBaseUrl = "https://quotes.example.com/" }))
            .Create(n, quote).HtmlBody.Should().Contain("href=\"https://quotes.example.com/quotes/");
    }

    [Fact]
    public async Task Signal_CollapsesManyNotifiesIntoOneWakeUp()
    {
        var signal = new QuoteNotificationSignal();

        signal.Notify();
        signal.Notify();
        signal.Notify();

        (await signal.WaitAsync(CancellationToken.None)).Should().BeTrue();

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        var second = async () => await signal.WaitAsync(cts.Token);
        await second.Should().ThrowAsync<OperationCanceledException>("only one wake-up was buffered");
    }
}
