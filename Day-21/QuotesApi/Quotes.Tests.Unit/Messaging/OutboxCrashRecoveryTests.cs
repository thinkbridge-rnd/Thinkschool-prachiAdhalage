using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using QuotesApi.Configuration;
using QuotesApi.Messaging;

namespace Quotes.Tests.Unit.Messaging;

/// <summary>
/// Day 20: the relay crashes in the middle of its work and no message is lost
/// or handled twice. A crash is a SimulatedCrashException thrown from an
/// IOutboxFaultInjector hook: it escapes the pass with nothing saved, which is
/// the state a killed process leaves in the database. Real SQL (SQLite) for
/// the claim, the lock and the concurrency token.
/// </summary>
public sealed class OutboxCrashRecoveryTests
{
    private static readonly DateTimeOffset Start = SqliteMessagingFixture.Start;
    private static readonly TimeSpan Lock = TimeSpan.FromMinutes(5);

    private static OutboxOptions Options(TimeSpan? retryBaseDelay = null) => new()
    {
        MaxAttempts = 3,
        RetryBaseDelay = retryBaseDelay ?? TimeSpan.FromSeconds(10),
        PollInterval = TimeSpan.FromSeconds(1),
        LockDuration = Lock
    };

    [Fact]
    public async Task CrashAfterPublish_BeforeMarkSent_RowStaysProcessing_ThenIsRepublishedWithTheSameMessageId()
    {
        var publisher = new CapturingPublisher();
        var crash = new CrashingFaultInjector(CrashingFaultInjector.Point.AfterPublish);
        await using var f = new SqliteMessagingFixture(new CapturingEmailSender(), publisher, Options(), crash);
        var (_, row) = await f.AddQuoteWithEventAsync("1");

        // 1. The relay publishes, then dies before saving "Published".
        var pass = async () => await f.RunPassAsync();
        await pass.Should().ThrowAsync<SimulatedCrashException>();

        publisher.Published.Should().Equal([row.Id], "the broker accepted the message before the crash");
        var afterCrash = await f.GetRowAsync(row.Id);
        afterCrash.Status.Should().Be(OutboxMessageStatus.Processing, "nothing was saved after the claim");
        afterCrash.Attempts.Should().Be(0);
        afterCrash.PublishedAt.Should().BeNull();
        afterCrash.LockedUntil.Should().Be(Start.UtcDateTime + Lock);

        // 2. While the dead relay's lock is still valid nobody touches the row.
        f.Clock.UtcNow = Start + Lock - TimeSpan.FromSeconds(1);
        (await f.RunPassAsync()).Should().Be(0, "the claim has not expired yet");

        // 3. Lock expired: the row is claimed again and published again, SAME MessageId.
        f.Clock.UtcNow = Start + Lock;
        (await f.RunPassAsync()).Should().Be(1);

        publisher.Published.Should().Equal([row.Id, row.Id], "at least once: the message went out twice, never zero times");
        var recovered = await f.GetRowAsync(row.Id);
        recovered.Status.Should().Be(OutboxMessageStatus.Published);
        recovered.Attempts.Should().Be(1);
        recovered.PublishedAt.Should().Be((Start + Lock).UtcDateTime);

        (await f.RunPassAsync()).Should().Be(0, "a Published row is never sent again");
    }

    [Fact]
    public async Task CrashAfterPublish_WithTheRealConsumers_NothingIsLost_AndNothingIsHandledTwice()
    {
        // In-memory transport: the "publish" delivers to the audit and email
        // consumers, then the relay dies before marking the row Published.
        var email = new CapturingEmailSender();
        var crash = new CrashingFaultInjector(CrashingFaultInjector.Point.AfterPublish);
        await using var f = new SqliteMessagingFixture(email, publisher: null, Options(), crash);
        var userId = await f.AddUserAsync("owner@example.com");
        var (quote, row) = await f.AddQuoteWithEventAsync(userId.ToString());

        var pass = async () => await f.RunPassAsync();
        await pass.Should().ThrowAsync<SimulatedCrashException>();

        (await f.GetRowAsync(row.Id)).Status.Should().Be(OutboxMessageStatus.Processing);
        email.Messages.Should().ContainSingle("the consumers got the message before the crash");
        (await f.WithDbAsync(db => db.AuditLogs.CountAsync())).Should().Be(1);

        // Restart + lock expiry: the same message (same MessageId) is delivered again.
        f.Clock.UtcNow = Start + Lock;
        (await f.RunPassAsync()).Should().Be(1);

        (await f.GetRowAsync(row.Id)).Status.Should().Be(OutboxMessageStatus.Published);

        // Idempotent consumers: the redelivery was a Duplicate for both.
        email.Messages.Should().ContainSingle("the email consumer saw the MessageId in ProcessedMessages and skipped it");
        var audit = await f.WithDbAsync(db => db.AuditLogs.AsNoTracking().ToListAsync());
        audit.Should().ContainSingle().Which.QuoteId.Should().Be(quote.Id);
        var processed = await f.WithDbAsync(db => db.ProcessedMessages.AsNoTracking().ToListAsync());
        processed.Should().HaveCount(2, "one key per consumer, written once");
        processed.Should().OnlyContain(p => p.MessageId == row.Id.ToString());
    }

    [Fact]
    public async Task CrashBeforePublish_NothingWasSent_RowIsRecovered_AndPublishedExactlyOnce()
    {
        var publisher = new CapturingPublisher();
        var crash = new CrashingFaultInjector(CrashingFaultInjector.Point.BeforePublish);
        await using var f = new SqliteMessagingFixture(new CapturingEmailSender(), publisher, Options(), crash);
        var (_, row) = await f.AddQuoteWithEventAsync("1");

        var pass = async () => await f.RunPassAsync();
        await pass.Should().ThrowAsync<SimulatedCrashException>();

        publisher.Published.Should().BeEmpty();
        (await f.GetRowAsync(row.Id)).Status.Should().Be(OutboxMessageStatus.Processing,
            "claimed, then the relay died: the row is not lost, it waits for its lock to expire");

        f.Clock.UtcNow = Start + Lock;
        (await f.RunPassAsync()).Should().Be(1);

        publisher.Published.Should().Equal([row.Id]);
        (await f.GetRowAsync(row.Id)).Status.Should().Be(OutboxMessageStatus.Published);
    }

    [Fact]
    public async Task CrashAfterPublish_OtherRowsInTheBatchAreNotLost()
    {
        // Three events; the relay dies on the first. The other two were never
        // claimed and stay Pending; the next pass sends them, the first one
        // follows once its lock expires.
        var publisher = new CapturingPublisher();
        var crash = new CrashingFaultInjector(CrashingFaultInjector.Point.AfterPublish);
        await using var f = new SqliteMessagingFixture(new CapturingEmailSender(), publisher, Options(), crash);
        var (_, first) = await f.AddQuoteWithEventAsync("1");
        f.Clock.UtcNow = Start.AddSeconds(1);
        var (_, second) = await f.AddQuoteWithEventAsync("1");
        f.Clock.UtcNow = Start.AddSeconds(2);
        var (_, third) = await f.AddQuoteWithEventAsync("1");
        f.Clock.UtcNow = Start.AddSeconds(3);

        var pass = async () => await f.RunPassAsync();
        await pass.Should().ThrowAsync<SimulatedCrashException>();

        (await f.GetRowAsync(first.Id)).Status.Should().Be(OutboxMessageStatus.Processing);
        (await f.GetRowAsync(second.Id)).Status.Should().Be(OutboxMessageStatus.Pending);
        (await f.GetRowAsync(third.Id)).Status.Should().Be(OutboxMessageStatus.Pending);

        (await f.RunPassAsync()).Should().Be(2, "the rows behind the crashed one go out at once");

        f.Clock.UtcNow = Start.AddSeconds(3) + Lock;
        (await f.RunPassAsync()).Should().Be(1, "the crashed row goes out after its lock expires");

        foreach (var id in new[] { first.Id, second.Id, third.Id })
            (await f.GetRowAsync(id)).Status.Should().Be(OutboxMessageStatus.Published);
        publisher.Published.Should().Equal([first.Id, second.Id, third.Id, first.Id]);
    }

    [Fact]
    public async Task Worker_SurvivesARelayCrash_AndARestartedWorkerFinishesTheRow()
    {
        // The worker treats the crash as a failed pass (logs, keeps running);
        // the row is left Processing. A new worker instance, i.e. the app
        // after a restart, has no memory of it: the table alone brings it back.
        var publisher = new CapturingPublisher();
        var crash = new CrashingFaultInjector(CrashingFaultInjector.Point.AfterPublish);
        await using var f = new SqliteMessagingFixture(new CapturingEmailSender(), publisher, Options(), crash);
        var (_, row) = await f.AddQuoteWithEventAsync("1");

        var first = NewWorker(f);
        await first.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => Task.FromResult(crash.Crashes == 1));
        await first.StopAsync(CancellationToken.None);
        first.ExecuteTask!.IsCompletedSuccessfully.Should().BeTrue("a crashed pass does not kill the worker");
        (await f.GetRowAsync(row.Id)).Status.Should().Be(OutboxMessageStatus.Processing);

        f.Clock.UtcNow = Start + Lock;
        var restarted = NewWorker(f);
        await restarted.StartAsync(CancellationToken.None);
        try
        {
            await WaitUntilAsync(async () => (await f.GetRowAsync(row.Id)).Status == OutboxMessageStatus.Published);
        }
        finally
        {
            await restarted.StopAsync(CancellationToken.None);
        }

        publisher.Published.Should().Equal([row.Id, row.Id]);
    }

    [Fact]
    public async Task SlowRelayWhoseLockExpired_CannotOverwriteTheRelayThatTookOver()
    {
        // Relay A claims the row and hangs on the broker past its lock. Relay
        // B takes the row over, publishes and marks it Published. When A
        // finally finishes, its "mark sent" hits the concurrency token
        // (LockedUntil changed) and is dropped: B's result stands.
        var publisher = new FirstPublishBlocksPublisher();
        await using var f = new SqliteMessagingFixture(new CapturingEmailSender(), publisher,
            Options() with { PublishTimeout = TimeSpan.FromMinutes(5), LockDuration = TimeSpan.FromMinutes(1) });
        var (_, row) = await f.AddQuoteWithEventAsync("1");

        var relayA = f.RunPassAsync();
        await publisher.FirstPublishStarted.WaitAsync(TimeSpan.FromSeconds(10));

        var takeOverAt = Start.AddMinutes(1);
        f.Clock.UtcNow = takeOverAt;
        (await f.RunPassAsync()).Should().Be(1, "relay B claims the row whose lock expired");
        var afterB = await f.GetRowAsync(row.Id);
        afterB.Status.Should().Be(OutboxMessageStatus.Published);

        f.Clock.UtcNow = Start.AddMinutes(2);
        publisher.ReleaseFirst();
        (await relayA).Should().Be(1, "relay A finishes without an error");

        var final = await f.GetRowAsync(row.Id);
        final.Status.Should().Be(OutboxMessageStatus.Published);
        final.PublishedAt.Should().Be(takeOverAt.UtcDateTime, "relay B's result was not overwritten by relay A");
        final.Attempts.Should().Be(1);
        publisher.Published.Should().Equal([row.Id, row.Id], "published twice; the consumers' dedupe absorbs that");
    }

    [Fact]
    public async Task SlowRelayWhoseLockExpired_CannotTurnAPublishedRowBackIntoAFailure()
    {
        // Same race, but relay A's publish FAILS after B already published:
        // A must not put the row back to Pending (that would send it a third time).
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var publisher = new DelegatePublisher(async _ =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                started.TrySetResult();
                await gate.Task;
                throw new InvalidOperationException("broker connection dropped");
            }
        });
        await using var f = new SqliteMessagingFixture(new CapturingEmailSender(), publisher,
            Options() with { PublishTimeout = TimeSpan.FromMinutes(5), LockDuration = TimeSpan.FromMinutes(1) });
        var (_, row) = await f.AddQuoteWithEventAsync("1");

        var relayA = f.RunPassAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));

        f.Clock.UtcNow = Start.AddMinutes(1);
        (await f.RunPassAsync()).Should().Be(1);

        gate.TrySetResult();
        await relayA;

        var final = await f.GetRowAsync(row.Id);
        final.Status.Should().Be(OutboxMessageStatus.Published);
        final.LastError.Should().BeNull();
    }

    private static OutboxPublisherWorker NewWorker(SqliteMessagingFixture f) => new(
        f.Services.GetRequiredService<IServiceScopeFactory>(),
        f.Services.GetRequiredService<OutboxSignal>(),
        f.Services.GetRequiredService<IOptions<OutboxOptions>>(),
        f.Services.GetRequiredService<IOptions<MessagingOptions>>(),
        NullLogger<OutboxPublisherWorker>.Instance);

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!await condition())
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException();
            await Task.Delay(50);
        }
    }

    private sealed class DelegatePublisher(Func<OutboxMessage, Task> publish) : IEventPublisher
    {
        public Task PublishAsync(OutboxMessage message, CancellationToken cancellationToken) => publish(message);
    }
}
