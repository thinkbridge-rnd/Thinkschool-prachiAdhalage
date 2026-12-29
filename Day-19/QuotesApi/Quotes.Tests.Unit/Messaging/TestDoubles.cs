using QuotesApi.Messaging;
using QuotesApi.Notifications;

namespace Quotes.Tests.Unit.Messaging;

internal sealed class CapturingEmailSender : IEmailSender
{
    public List<EmailMessage> Messages { get; } = [];
    public int FailuresLeft { get; set; }

    public Task<EmailSendResult> SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        lock (Messages)
        {
            if (FailuresLeft > 0)
            {
                FailuresLeft--;
                throw new InvalidOperationException("provider down");
            }

            Messages.Add(message);
            return Task.FromResult(new EmailSendResult($"captured-{Messages.Count}"));
        }
    }
}

internal sealed class CapturingPublisher : IEventPublisher
{
    public List<Guid> Published { get; } = [];

    public Task PublishAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        lock (Published)
            Published.Add(message.Id);
        return Task.CompletedTask;
    }
}

internal sealed class AlwaysFailingPublisher : IEventPublisher
{
    public int Calls { get; private set; }

    public Task PublishAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        Calls++;
        throw new InvalidOperationException("broker down");
    }
}

internal sealed class SlowPublisher(TimeSpan delay) : IEventPublisher
{
    private readonly TaskCompletionSource _firstStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _completed;

    public Task FirstPublishStarted => _firstStarted.Task;
    public int Completed => Volatile.Read(ref _completed);

    public async Task PublishAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        _firstStarted.TrySetResult();
        await Task.Delay(delay, cancellationToken);
        Interlocked.Increment(ref _completed);
    }
}
