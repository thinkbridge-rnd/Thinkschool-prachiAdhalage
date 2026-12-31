using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using QuotesApi.Configuration;
using QuotesApi.Messaging;

namespace Quotes.Tests.Unit.Messaging;

/// <summary>
/// Day 19: the outbox processor and the publisher BackgroundService (the Day
/// 18 loop, now publishing events) against in-memory SQLite.
/// </summary>
public sealed class OutboxPublisherTests
{
    private static readonly DateTimeOffset Start = SqliteMessagingFixture.Start;

    [Fact]
    public async Task Processor_PublishesDueRow_AndMarksItPublished()
    {
        var publisher = new CapturingPublisher();
        await using var f = new SqliteMessagingFixture(new CapturingEmailSender(), publisher);
        var (_, row) = await f.AddQuoteWithEventAsync("1");

        (await f.RunPassAsync()).Should().Be(1);

        publisher.Published.Should().Equal(row.Id);
        var saved = await f.GetRowAsync(row.Id);
        saved.Status.Should().Be(OutboxMessageStatus.Published);
        saved.Attempts.Should().Be(1);

        (await f.RunPassAsync()).Should().Be(0, "a published row is never published again");
    }

    [Fact]
    public async Task Processor_RetriesWithBackoff_ThenGivesUp()
    {
        var publisher = new AlwaysFailingPublisher();
        await using var f = new SqliteMessagingFixture(new CapturingEmailSender(), publisher);
        var (_, row) = await f.AddQuoteWithEventAsync("1");

        await f.RunPassAsync();                             // attempt 1 at t0, next at t0+10s
        (await f.GetRowAsync(row.Id)).Status.Should().Be(OutboxMessageStatus.Pending);

        f.Clock.UtcNow = Start.AddSeconds(5);
        (await f.RunPassAsync()).Should().Be(0, "backoff: not due yet");

        f.Clock.UtcNow = Start.AddSeconds(10);
        await f.RunPassAsync();                             // attempt 2, next at +20s

        f.Clock.UtcNow = Start.AddSeconds(30);
        await f.RunPassAsync();                             // attempt 3 = MaxAttempts

        var saved = await f.GetRowAsync(row.Id);
        saved.Status.Should().Be(OutboxMessageStatus.Failed);
        saved.Attempts.Should().Be(3);
        saved.LastError.Should().Contain("broker down");
        publisher.Calls.Should().Be(3);

        f.Clock.UtcNow = Start.AddHours(1);
        (await f.RunPassAsync()).Should().Be(0, "a failed row is not retried");
    }

    [Fact]
    public async Task Processor_TakesOverRowWhoseLockExpired()
    {
        // A publisher claimed the row and crashed: it is stuck in Processing.
        var publisher = new CapturingPublisher();
        await using var f = new SqliteMessagingFixture(new CapturingEmailSender(), publisher);
        var (_, row) = await f.AddQuoteWithEventAsync("1");

        await f.WithDbAsync(db => db.OutboxMessages
            .Where(m => m.Id == row.Id)
            .ExecuteUpdateAsync(s => s
                .SetProperty(m => m.Status, OutboxMessageStatus.Processing)
                .SetProperty(m => m.LockedUntil, Start.UtcDateTime.AddMinutes(5))));

        (await f.RunPassAsync()).Should().Be(0, "the lock is still held");

        f.Clock.UtcNow = Start.AddMinutes(5);
        (await f.RunPassAsync()).Should().Be(1);
        (await f.GetRowAsync(row.Id)).Status.Should().Be(OutboxMessageStatus.Published);
    }

    [Fact]
    public async Task Processor_WhenStoppingBeforeAPass_ClaimsNothing()
    {
        var publisher = new CapturingPublisher();
        await using var f = new SqliteMessagingFixture(new CapturingEmailSender(), publisher);
        var (_, row) = await f.AddQuoteWithEventAsync("1");

        using var stopped = new CancellationTokenSource();
        await stopped.CancelAsync();

        var pass = async () => await f.RunPassAsync(stopped.Token);
        await pass.Should().ThrowAsync<OperationCanceledException>();

        publisher.Published.Should().BeEmpty();
        (await f.GetRowAsync(row.Id)).Status.Should().Be(OutboxMessageStatus.Pending);
    }

    [Fact]
    public async Task Worker_PublishesAsSoonAsItIsSignalled()
    {
        var publisher = new CapturingPublisher();
        await using var f = new SqliteMessagingFixture(new CapturingEmailSender(), publisher,
            new OutboxOptions { PollInterval = TimeSpan.FromMinutes(10) });
        var worker = NewWorker(f);

        await worker.StartAsync(CancellationToken.None);
        try
        {
            await Task.Delay(200); // first pass finds nothing; the worker waits (poll is 10 minutes)
            var (_, row) = await f.AddQuoteWithEventAsync("1");
            f.Services.GetRequiredService<OutboxSignal>().Notify();

            await WaitUntilAsync(async () => (await f.GetRowAsync(row.Id)).Status == OutboxMessageStatus.Published);
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task Worker_GracefulShutdown_FinishesInFlightPublish_AndLeavesTheRestPending()
    {
        var publisher = new SlowPublisher(TimeSpan.FromMilliseconds(500));
        await using var f = new SqliteMessagingFixture(new CapturingEmailSender(), publisher);
        var (_, first) = await f.AddQuoteWithEventAsync("1");
        f.Clock.UtcNow = Start.AddSeconds(1); // ordered by CreatedAt
        var (_, second) = await f.AddQuoteWithEventAsync("1");
        var worker = NewWorker(f);

        await worker.StartAsync(CancellationToken.None);
        await publisher.FirstPublishStarted.WaitAsync(TimeSpan.FromSeconds(10));

        // Shutdown arrives while the first event is being published.
        await worker.StopAsync(CancellationToken.None);

        publisher.Completed.Should().Be(1, "the publish in progress was allowed to finish");
        (await f.GetRowAsync(first.Id)).Status.Should().Be(OutboxMessageStatus.Published, "its result was saved");
        var rest = await f.GetRowAsync(second.Id);
        rest.Status.Should().Be(OutboxMessageStatus.Pending, "no new row is claimed after shutdown starts");
        rest.Attempts.Should().Be(0);
        worker.ExecuteTask!.IsCompletedSuccessfully.Should().BeTrue();
    }

    [Fact]
    public async Task Worker_SurvivesAFailingPass()
    {
        // The database disappears: the pass throws, the worker logs and keeps running.
        await using var f = new SqliteMessagingFixture(new CapturingEmailSender(), new CapturingPublisher());
        f.Connection.Close();
        var worker = NewWorker(f);

        await worker.StartAsync(CancellationToken.None);
        await Task.Delay(300);

        worker.ExecuteTask!.IsCompleted.Should().BeFalse();
        await worker.StopAsync(CancellationToken.None);
        worker.ExecuteTask.IsCompletedSuccessfully.Should().BeTrue();
    }

    [Fact]
    public async Task InMemoryTransport_DeliversToBothHandlers_AndARetryDoesNotDuplicate()
    {
        // Email fails on the first publish: the row is retried and the event
        // reaches the audit handler a second time, which skips it (same MessageId).
        var email = new CapturingEmailSender { FailuresLeft = 1 };
        await using var f = new SqliteMessagingFixture(email, publisher: null,
            new OutboxOptions { MaxAttempts = 3, RetryBaseDelay = TimeSpan.Zero });
        var userId = await f.AddUserAsync("owner@example.com");
        var (_, row) = await f.AddQuoteWithEventAsync(userId.ToString());

        await f.RunPassAsync();
        var afterFirst = await f.GetRowAsync(row.Id);
        afterFirst.Status.Should().Be(OutboxMessageStatus.Pending);
        afterFirst.LastError.Should().Contain(QuoteCreatedEmailHandler.Name);

        await f.RunPassAsync();
        (await f.GetRowAsync(row.Id)).Status.Should().Be(OutboxMessageStatus.Published);

        email.Messages.Should().ContainSingle(m => m.To == "owner@example.com");
        (await f.WithDbAsync(db => db.AuditLogs.CountAsync())).Should().Be(1);
        (await f.WithDbAsync(db => db.ProcessedMessages.CountAsync())).Should().Be(2);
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
}
