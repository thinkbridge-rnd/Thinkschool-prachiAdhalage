using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using QuotesApi.Common;
using QuotesApi.Configuration;
using QuotesApi.Data;
using QuotesApi.Models;
using QuotesApi.Notifications;

namespace Quotes.Tests.Unit.Notifications;

/// <summary>
/// Day 18: the processor and the BackgroundService against a real (in-memory
/// SQLite) database, so the claim UPDATE and the status changes are real SQL.
/// </summary>
public sealed class QuoteNotificationWorkerTests : IAsyncDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 12, 28, 10, 0, 0, TimeSpan.Zero);

    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly FakeClock _clock = new() { UtcNow = Start };

    private ServiceProvider BuildServices(IEmailSender sender, EmailOptions? options = null)
    {
        _connection.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<QuotesDbContext>(o => o.UseSqlite(_connection));
        services.AddSingleton<IClock>(_clock);
        services.AddSingleton(sender);
        services.AddSingleton(Options.Create(options ?? new EmailOptions
        {
            MaxAttempts = 3,
            RetryBaseDelay = TimeSpan.FromSeconds(10),
            PollInterval = TimeSpan.FromSeconds(1)
        }));
        services.AddSingleton<QuoteNotificationSignal>();
        services.AddSingleton<QuoteNotificationEmailFactory>();
        services.AddScoped<QuoteNotificationProcessor>();

        var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<QuotesDbContext>().Database.EnsureCreated();
        return provider;
    }

    private static async Task<int> AddNotificationAsync(ServiceProvider sp, string recipient = "owner@example.com")
    {
        using var scope = sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
        var quote = Quote.Create("Author", "Text", "1", Start).Value!;
        var notification = QuoteNotification.ForNewQuote(quote, recipient, Start);
        db.Quotes.Add(quote);
        db.QuoteNotifications.Add(notification);
        await db.SaveChangesAsync();
        return notification.Id;
    }

    private static async Task<QuoteNotification> GetAsync(ServiceProvider sp, int id)
    {
        using var scope = sp.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<QuotesDbContext>()
            .QuoteNotifications.AsNoTracking().IgnoreQueryFilters().SingleAsync(n => n.Id == id);
    }

    private static async Task<int> RunPassAsync(ServiceProvider sp, CancellationToken stoppingToken = default)
    {
        using var scope = sp.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<QuoteNotificationProcessor>()
            .ProcessDueAsync(stoppingToken);
    }

    [Fact]
    public async Task Processor_SendsDueRow_AndMarksItSent()
    {
        var sender = new CapturingSender();
        await using var sp = BuildServices(sender);
        var id = await AddNotificationAsync(sp);

        (await RunPassAsync(sp)).Should().Be(1);

        sender.Messages.Should().ContainSingle(m => m.To == "owner@example.com");
        var row = await GetAsync(sp, id);
        row.Status.Should().Be(QuoteNotificationStatus.Sent);
        row.ProviderMessageId.Should().Be("captured-1");

        (await RunPassAsync(sp)).Should().Be(0, "a sent row is never sent again");
        sender.Messages.Should().HaveCount(1);
    }

    [Fact]
    public async Task Processor_RetriesWithBackoff_ThenGivesUp()
    {
        var sender = new AlwaysFailingSender();
        await using var sp = BuildServices(sender);
        var id = await AddNotificationAsync(sp);

        await RunPassAsync(sp);                         // attempt 1 at t0, next at t0+10s
        (await GetAsync(sp, id)).Status.Should().Be(QuoteNotificationStatus.Pending);

        _clock.UtcNow = Start.AddSeconds(5);
        (await RunPassAsync(sp)).Should().Be(0, "backoff: not due yet");

        _clock.UtcNow = Start.AddSeconds(10);
        await RunPassAsync(sp);                         // attempt 2, next at +20s

        _clock.UtcNow = Start.AddSeconds(30);
        await RunPassAsync(sp);                         // attempt 3 = MaxAttempts

        var row = await GetAsync(sp, id);
        row.Status.Should().Be(QuoteNotificationStatus.Failed);
        row.Attempts.Should().Be(3);
        sender.Calls.Should().Be(3);

        _clock.UtcNow = Start.AddHours(1);
        (await RunPassAsync(sp)).Should().Be(0, "a failed row is not retried");
    }

    [Fact]
    public async Task Processor_TakesOverRowWhoseLockExpired()
    {
        // A worker claimed the row and then the process crashed: it is stuck in
        // Processing. Once the lock expires another pass sends it.
        var sender = new CapturingSender();
        await using var sp = BuildServices(sender);
        var id = await AddNotificationAsync(sp);

        using (var scope = sp.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<QuotesDbContext>().QuoteNotifications
                .IgnoreQueryFilters()
                .Where(n => n.Id == id)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(n => n.Status, QuoteNotificationStatus.Processing)
                    .SetProperty(n => n.LockedUntil, Start.UtcDateTime.AddMinutes(5)));
        }

        (await RunPassAsync(sp)).Should().Be(0, "the lock is still held");

        _clock.UtcNow = Start.AddMinutes(5);
        (await RunPassAsync(sp)).Should().Be(1);
        (await GetAsync(sp, id)).Status.Should().Be(QuoteNotificationStatus.Sent);
    }

    [Fact]
    public async Task Processor_WhenStoppingBeforeAPass_ClaimsNothing()
    {
        var sender = new CapturingSender();
        await using var sp = BuildServices(sender);
        var id = await AddNotificationAsync(sp);

        using var stopped = new CancellationTokenSource();
        await stopped.CancelAsync();

        var pass = async () => await RunPassAsync(sp, stopped.Token);
        await pass.Should().ThrowAsync<OperationCanceledException>();

        sender.Messages.Should().BeEmpty();
        (await GetAsync(sp, id)).Status.Should().Be(QuoteNotificationStatus.Pending);
    }

    [Fact]
    public async Task Worker_SendsAsSoonAsItIsSignalled()
    {
        var sender = new CapturingSender();
        await using var sp = BuildServices(sender, new EmailOptions { PollInterval = TimeSpan.FromMinutes(10) });
        var worker = NewWorker(sp);

        await worker.StartAsync(CancellationToken.None);
        try
        {
            await Task.Delay(200); // first pass finds nothing, worker waits (poll is 10 minutes)
            var id = await AddNotificationAsync(sp);
            sp.GetRequiredService<QuoteNotificationSignal>().Notify();

            await WaitUntilAsync(async () => (await GetAsync(sp, id)).Status == QuoteNotificationStatus.Sent);
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task Worker_GracefulShutdown_FinishesInFlightEmail_AndLeavesTheRestPending()
    {
        var sender = new SlowSender(TimeSpan.FromMilliseconds(500));
        await using var sp = BuildServices(sender);
        var first = await AddNotificationAsync(sp, "first@example.com");
        var second = await AddNotificationAsync(sp, "second@example.com");
        var worker = NewWorker(sp);

        await worker.StartAsync(CancellationToken.None);
        await sender.FirstSendStarted.WaitAsync(TimeSpan.FromSeconds(10));

        // Shutdown arrives while the first email is being sent.
        await worker.StopAsync(CancellationToken.None);

        sender.Completed.Should().Be(1, "the send in progress was allowed to finish");
        (await GetAsync(sp, first)).Status.Should().Be(QuoteNotificationStatus.Sent, "its result was saved");
        var rest = await GetAsync(sp, second);
        rest.Status.Should().Be(QuoteNotificationStatus.Pending, "no new row is claimed after shutdown starts");
        rest.Attempts.Should().Be(0);
        worker.ExecuteTask!.IsCompletedSuccessfully.Should().BeTrue();
    }

    [Fact]
    public async Task Worker_SurvivesAFailingPass()
    {
        // The database disappears: the pass throws, the worker logs it and keeps running.
        var sender = new CapturingSender();
        await using var sp = BuildServices(sender);
        _connection.Close();
        var worker = NewWorker(sp);

        await worker.StartAsync(CancellationToken.None);
        await Task.Delay(300);

        worker.ExecuteTask!.IsCompleted.Should().BeFalse();
        await worker.StopAsync(CancellationToken.None);
        worker.ExecuteTask.IsCompletedSuccessfully.Should().BeTrue();
    }

    private static QuoteNotificationWorker NewWorker(ServiceProvider sp) => new(
        sp.GetRequiredService<IServiceScopeFactory>(),
        sp.GetRequiredService<QuoteNotificationSignal>(),
        sp.GetRequiredService<IOptions<EmailOptions>>(),
        NullLogger<QuoteNotificationWorker>.Instance);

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

    public async ValueTask DisposeAsync() => await _connection.DisposeAsync();

    private sealed class CapturingSender : IEmailSender
    {
        public List<EmailMessage> Messages { get; } = [];

        public Task<EmailSendResult> SendAsync(EmailMessage message, CancellationToken cancellationToken)
        {
            lock (Messages)
            {
                Messages.Add(message);
                return Task.FromResult(new EmailSendResult($"captured-{Messages.Count}"));
            }
        }
    }

    private sealed class AlwaysFailingSender : IEmailSender
    {
        public int Calls { get; private set; }

        public Task<EmailSendResult> SendAsync(EmailMessage message, CancellationToken cancellationToken)
        {
            Calls++;
            throw new InvalidOperationException("provider down");
        }
    }

    private sealed class SlowSender(TimeSpan delay) : IEmailSender
    {
        private readonly TaskCompletionSource _firstStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _completed;

        public Task FirstSendStarted => _firstStarted.Task;
        public int Completed => Volatile.Read(ref _completed);

        public async Task<EmailSendResult> SendAsync(EmailMessage message, CancellationToken cancellationToken)
        {
            _firstStarted.TrySetResult();
            await Task.Delay(delay, cancellationToken);
            Interlocked.Increment(ref _completed);
            return new EmailSendResult("slow");
        }
    }
}
