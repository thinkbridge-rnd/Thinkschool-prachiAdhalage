using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using QuotesApi.Common;
using QuotesApi.Configuration;
using QuotesApi.Data;
using QuotesApi.Messaging;
using QuotesApi.Models;
using QuotesApi.Notifications;

namespace Quotes.Tests.Unit.Messaging;

/// <summary>
/// Day 19: the outbox, the publisher and both handlers wired against a real
/// in-memory SQLite database, so claims, primary keys and status changes are
/// real SQL. The publisher and email sender are test doubles.
/// </summary>
public sealed class SqliteMessagingFixture : IAsyncDisposable
{
    public static readonly DateTimeOffset Start = new(2026, 12, 29, 10, 0, 0, TimeSpan.Zero);

    public SqliteConnection Connection { get; } = new("Data Source=:memory:");
    public FakeClock Clock { get; } = new() { UtcNow = Start };
    public ServiceProvider Services { get; }

    public SqliteMessagingFixture(
        IEmailSender emailSender,
        IEventPublisher? publisher = null,
        OutboxOptions? outbox = null,
        IOutboxFaultInjector? faults = null)
    {
        Connection.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<QuotesDbContext>(o => o.UseSqlite(Connection));
        services.AddSingleton<IClock>(Clock);
        services.AddSingleton(emailSender);
        services.AddSingleton(Options.Create(new EmailOptions()));
        services.AddSingleton(Options.Create(new MessagingOptions { InstanceName = "unit" }));
        services.AddSingleton(Options.Create(outbox ?? new OutboxOptions
        {
            MaxAttempts = 3,
            RetryBaseDelay = TimeSpan.FromSeconds(10),
            PollInterval = TimeSpan.FromSeconds(1)
        }));
        services.AddSingleton<QuoteNotificationEmailFactory>();
        services.AddScoped<IOwnerEmailResolver, OwnerEmailResolver>();
        services.AddScoped<ProcessedMessageStore>();
        services.AddScoped<QuoteCreatedEmailHandler>();
        services.AddScoped<QuoteCreatedAuditHandler>();
        services.AddSingleton<OutboxSignal>();
        services.AddScoped<OutboxProcessor>();
        services.AddSingleton(faults ?? NoOutboxFaults.Instance); // Day 20: crash points
        services.AddScoped(sp => new QuotesApi.QuoteRepository(
            sp.GetRequiredService<QuotesDbContext>(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<QuotesApi.QuoteRepository>.Instance));
        if (publisher is null)
            services.AddSingleton<IEventPublisher, InMemoryEventPublisher>();
        else
            services.AddSingleton(publisher);

        Services = services.BuildServiceProvider();
        using var scope = Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<QuotesDbContext>().Database.EnsureCreated();
    }

    public async Task<T> WithDbAsync<T>(Func<QuotesDbContext, Task<T>> work)
    {
        await using var scope = Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<QuotesDbContext>());
    }

    public async Task<int> AddUserAsync(string email) => await WithDbAsync(async db =>
    {
        var user = new User(email, "hash");
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user.Id;
    });

    /// <summary>Saves a quote and its QuoteCreated outbox row, like POST /api/quotes.</summary>
    public async Task<(Quote Quote, OutboxMessage Row)> AddQuoteWithEventAsync(string ownerId, string author = "Author")
        => await WithDbAsync(async db =>
        {
            var quote = Quote.Create(author, "Text", ownerId, Start).Value!;
            db.Quotes.Add(quote);
            await db.SaveChangesAsync();
            var row = OutboxMessage.ForQuoteCreated(quote, Clock.UtcNow, "trace");
            db.OutboxMessages.Add(row);
            await db.SaveChangesAsync();
            return (quote, row);
        });

    public Task<OutboxMessage> GetRowAsync(Guid id) =>
        WithDbAsync(db => db.OutboxMessages.AsNoTracking().SingleAsync(m => m.Id == id));

    public async Task<int> RunPassAsync(CancellationToken stoppingToken = default)
    {
        await using var scope = Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<OutboxProcessor>().ProcessDueAsync(stoppingToken);
    }

    public async Task<HandleResult> HandleAsync<THandler>(InboundMessage message) where THandler : IMessageHandler
    {
        await using var scope = Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<THandler>().HandleAsync(message, CancellationToken.None);
    }

    public static InboundMessage ToInbound(OutboxMessage row, int deliveryCount = 1) =>
        new(row.Id.ToString(), row.Type, BinaryData.FromString(row.Payload), deliveryCount, row.CorrelationId);

    public async ValueTask DisposeAsync()
    {
        await Services.DisposeAsync();
        await Connection.DisposeAsync();
    }
}
