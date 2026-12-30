using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using QuotesApi.Data;
using QuotesApi.Messaging;

namespace QuotesApi.Tests;

/// <summary>
/// Day 20: the transactional outbox end to end, against a real SQL Server
/// (Docker) and the real host: POST /api/quotes, the background relay, the
/// in-memory transport and both idempotent consumers.
///
///   1. The relay is killed after the broker accepted the message and before
///      the row was marked Published: the message is published again after
///      the lock expires, and each consumer still acts exactly once.
///   2. The outbox INSERT fails: the quote INSERT is rolled back with it.
///   3. The quote and its event are linked by the EF Core relationship.
///
/// The clock is a FakeClock: the test moves it past the lock instead of
/// waiting. Short timings come from test settings; appsettings.json keeps
/// the real ones.
/// </summary>
[Collection(SqlServerFixture.CollectionName)]
public class OutboxCrashRecoveryTests
{
    private const string TestEmail = "test@example.com";
    private const string TestPassword = "TestPassword123!";
    private static readonly TimeSpan Lock = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task RelayCrashesAfterPublish_BeforeMarkSent_MessageIsRepublishedAfterTheLock_AndConsumedOnce()
    {
        var clock = new FakeClock { UtcNow = DateTimeOffset.UtcNow };
        var crash = new CrashOnceAfterPublish();
        await using var factory = new TestWebApplicationFactory(
            clockOverride: clock,
            outboxFaults: crash,
            settings: new Dictionary<string, string?>
            {
                ["Outbox:LockDuration"] = Lock.ToString(),
                ["Outbox:PublishTimeout"] = "00:00:05"
            });
        using var client = await LoggedInClientAsync(factory);

        using var response = await client.PostAsJsonAsync("/api/quotes",
            new { author = "Grace Hopper", text = "The most dangerous phrase is: we've always done it this way." });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var quoteId = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();

        // 1. Relay: claim -> publish (consumers run) -> CRASH before "Published" is saved.
        await WaitForAsync(async () => crash.Crashes == 1 && await CountAsync(factory, db => db.AuditLogs) == 1);

        var afterCrash = await SingleOutboxAsync(factory);
        afterCrash.Status.Should().Be(OutboxMessageStatus.Processing, "the crash left the claim, nothing else");
        afterCrash.Attempts.Should().Be(0);
        afterCrash.PublishedAt.Should().BeNull();
        afterCrash.QuoteId.Should().Be(quoteId);
        factory.EmailSender.Sent.Should().ContainSingle("the message reached the consumers before the crash");

        // 2. The worker keeps polling (every second) but the dead relay's lock still holds.
        await Task.Delay(TimeSpan.FromSeconds(2.5));
        (await SingleOutboxAsync(factory)).Status.Should().Be(OutboxMessageStatus.Processing);

        // 3. Lock expires: the row is claimed and published again, same MessageId.
        clock.UtcNow += Lock + TimeSpan.FromSeconds(1);
        var recovered = await WaitForAsync(async () =>
        {
            var m = await SingleOutboxAsync(factory);
            return m.Status == OutboxMessageStatus.Published ? m : null;
        });
        recovered.Id.Should().Be(afterCrash.Id);
        recovered.Attempts.Should().Be(1);
        recovered.LastError.Should().BeNull();

        // Nothing lost, nothing done twice: the second delivery was a Duplicate for both consumers.
        factory.EmailSender.Sent.Should().ContainSingle();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
        (await db.AuditLogs.AsNoTracking().SingleAsync()).MessageId.Should().Be(recovered.Id.ToString());
        var processed = await db.ProcessedMessages.AsNoTracking().ToListAsync();
        processed.Select(p => p.Consumer).Should().BeEquivalentTo(
            [QuoteCreatedAuditHandler.Name, QuoteCreatedEmailHandler.Name]);
        processed.Should().OnlyContain(p => p.MessageId == recovered.Id.ToString());
    }

    [Fact]
    public async Task CreateQuote_WhenTheOutboxInsertFails_Returns500_AndNeitherTheQuoteNorTheEventIsSaved()
    {
        await using var factory = new TestWebApplicationFactory(dbInterceptors: [new FailOutboxInsert()]);
        using var client = await LoggedInClientAsync(factory);
        var quotesBefore = await CountAsync(factory, db => db.Quotes.IgnoreQueryFilters());

        using var response = await client.PostAsJsonAsync("/api/quotes",
            new { author = "Author", text = "Both or neither." });

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        (await CountAsync(factory, db => db.Quotes.IgnoreQueryFilters())).Should().Be(quotesBefore,
            "the quote INSERT was rolled back together with the failed outbox INSERT");
        (await CountAsync(factory, db => db.OutboxMessages)).Should().Be(0);

        await Task.Delay(TimeSpan.FromSeconds(1.5)); // one relay poll
        factory.EmailSender.Sent.Should().BeEmpty("there is no event, so nothing is ever published");
        (await CountAsync(factory, db => db.AuditLogs)).Should().Be(0);
    }

    [Fact]
    public async Task CreateQuote_TheQuoteAndItsEventAreLinked_ByTheEfCoreRelationship()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = await LoggedInClientAsync(factory);

        using var response = await client.PostAsJsonAsync("/api/quotes",
            new { author = "Linus", text = "Talk is cheap. Show me the code." });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var quoteId = body.GetProperty("id").GetInt32();
        body.TryGetProperty("outboxMessages", out _).Should().BeFalse("the navigation is never part of the API response");

        var published = await WaitForAsync(async () =>
        {
            var m = await SingleOutboxAsync(factory);
            return m.Status == OutboxMessageStatus.Published ? m : null;
        });

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
            var quote = await db.Quotes.AsNoTracking().Include(q => q.OutboxMessages).SingleAsync(q => q.Id == quoteId);
            quote.OutboxMessages.Should().ContainSingle().Which.Id.Should().Be(published.Id);

            var row = await db.OutboxMessages.AsNoTracking().Include(m => m.Quote).SingleAsync();
            row.Quote!.Author.Should().Be("Linus");
        }

        // Dev endpoint for the live demo reads the same relationship.
        using var events = await client.GetAsync($"/api/dev/messaging/quotes/{quoteId}/events");
        events.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = await events.Content.ReadFromJsonAsync<JsonElement>();
        var only = json.GetProperty("events").EnumerateArray().Should().ContainSingle().Subject;
        only.GetProperty("messageId").GetGuid().Should().Be(published.Id);
        only.GetProperty("status").GetString().Should().Be("Published");
    }

    /// <summary>The relay "process" dies once, right after the publish; after that it behaves.</summary>
    private sealed class CrashOnceAfterPublish : IOutboxFaultInjector
    {
        private int _crashes;

        public int Crashes => Volatile.Read(ref _crashes);

        public void BeforePublish(OutboxMessage message) { }

        public void AfterPublish(OutboxMessage message)
        {
            if (Interlocked.Increment(ref _crashes) == 1)
                throw new SimulatedRelayCrashException(message.Id);
            Interlocked.Decrement(ref _crashes);
        }
    }

    private sealed class SimulatedRelayCrashException(Guid id)
        : Exception($"Simulated relay crash after publishing {id}, before marking it Published");

    /// <summary>Makes the outbox INSERT fail, after the quote INSERT already ran in the transaction.</summary>
    private sealed class FailOutboxInsert : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var addsOutboxRow = eventData.Context!.ChangeTracker.Entries<OutboxMessage>()
                .Any(e => e.State == EntityState.Added);
            if (addsOutboxRow)
                throw new InvalidOperationException("Simulated database failure on the outbox INSERT");
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    private static async Task<HttpClient> LoggedInClientAsync(TestWebApplicationFactory factory)
    {
        var client = factory.CreateClient();
        using var login = await client.PostAsJsonAsync("/api/auth/login",
            new { email = TestEmail, password = TestPassword });
        login.EnsureSuccessStatusCode();

        var token = (await login.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("access_token").GetString();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static async Task<OutboxMessage> SingleOutboxAsync(TestWebApplicationFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
        return await db.OutboxMessages.AsNoTracking().SingleAsync();
    }

    private static async Task<int> CountAsync<T>(TestWebApplicationFactory factory, Func<QuotesDbContext, IQueryable<T>> set)
    {
        using var scope = factory.Services.CreateScope();
        return await set(scope.ServiceProvider.GetRequiredService<QuotesDbContext>()).CountAsync();
    }

    private static async Task WaitForAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!await condition())
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException("Condition was not met within 15 seconds.");
            await Task.Delay(100);
        }
    }

    private static async Task<T> WaitForAsync<T>(Func<Task<T?>> probe) where T : class
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (true)
        {
            if (await probe() is { } value)
                return value;
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException("Condition was not met within 15 seconds.");
            await Task.Delay(100);
        }
    }
}
