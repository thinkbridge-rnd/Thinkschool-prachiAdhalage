using System.Collections.Concurrent;
using QuotesApi.Notifications;

namespace QuotesApi.Tests;

/// <summary>Day 18: records emails instead of sending them.</summary>
public sealed class RecordingEmailSender : IEmailSender
{
    public ConcurrentQueue<EmailMessage> Sent { get; } = new();

    public Task<EmailSendResult> SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        Sent.Enqueue(message);
        return Task.FromResult(new EmailSendResult($"test-{Sent.Count}"));
    }
}

/// <summary>Day 18: an email provider that is always down.</summary>
public sealed class FailingEmailSender : IEmailSender
{
    private int _calls;

    public int Calls => Volatile.Read(ref _calls);

    public Task<EmailSendResult> SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);
        throw new InvalidOperationException("Simulated email provider outage");
    }
}

/// <summary>Day 19: down for the first <c>failures</c> calls, then records like RecordingEmailSender.</summary>
public sealed class FlakyEmailSender : IEmailSender
{
    private int _calls;
    private readonly int _failures;

    public FlakyEmailSender(int failures) => _failures = failures;

    public int Calls => Volatile.Read(ref _calls);

    public ConcurrentQueue<EmailMessage> Sent { get; } = new();

    public Task<EmailSendResult> SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        if (Interlocked.Increment(ref _calls) <= _failures)
            throw new InvalidOperationException("Simulated email provider outage");

        Sent.Enqueue(message);
        return Task.FromResult(new EmailSendResult($"flaky-{Sent.Count}"));
    }
}
