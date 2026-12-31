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

/// <summary>
/// Day 20: stands in for the relay process dying. Thrown from an
/// IOutboxFaultInjector hook it escapes the pass with nothing saved, which is
/// what a killed process leaves behind.
/// </summary>
internal sealed class SimulatedCrashException(string message) : Exception(message);

/// <summary>
/// Day 20: crashes the relay at one point, the first N times only (the
/// "process" then comes back without the fault, like a restart).
/// </summary>
internal sealed class CrashingFaultInjector : IOutboxFaultInjector
{
    public enum Point { BeforePublish, AfterPublish }

    private readonly Point _point;
    private int _crashesLeft;

    public CrashingFaultInjector(Point point, int crashes = 1)
    {
        _point = point;
        _crashesLeft = crashes;
    }

    public int Crashes { get; private set; }

    public void BeforePublish(OutboxMessage message) => MaybeCrash(Point.BeforePublish, message);

    public void AfterPublish(OutboxMessage message) => MaybeCrash(Point.AfterPublish, message);

    private void MaybeCrash(Point point, OutboxMessage message)
    {
        if (point != _point || Interlocked.Decrement(ref _crashesLeft) < 0)
            return;

        Crashes++;
        throw new SimulatedCrashException($"relay killed at {point} of {message.Id}");
    }
}

/// <summary>
/// Day 20: the first publish blocks until released (a relay stuck on a slow
/// broker); every later publish goes straight through. Records every call.
/// </summary>
internal sealed class FirstPublishBlocksPublisher : IEventPublisher
{
    private readonly TaskCompletionSource _firstStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _calls;

    public List<Guid> Published { get; } = [];
    public Task FirstPublishStarted => _firstStarted.Task;
    public void ReleaseFirst() => _release.TrySetResult();

    public async Task PublishAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        if (Interlocked.Increment(ref _calls) == 1)
        {
            _firstStarted.TrySetResult();
            await _release.Task;
        }

        lock (Published)
            Published.Add(message.Id);
    }
}
