using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QuotesApi;
using QuotesApi.Messaging;
using QuotesApi.Models;

namespace Quotes.Tests.Unit.Messaging;

/// <summary>
/// Day 20: the write side of the outbox. QuoteRepository.AddAsync saves the
/// quote and its outbox row in ONE transaction (real SQLite), and the two are
/// linked by the EF Core relationship Quote 1..* OutboxMessage.
/// </summary>
public sealed class OutboxTransactionTests
{
    private static readonly DateTimeOffset Start = SqliteMessagingFixture.Start;

    [Fact]
    public async Task AddAsync_SavesTheQuoteAndItsOutboxRowTogether_LinkedByTheForeignKey()
    {
        await using var f = new SqliteMessagingFixture(new CapturingEmailSender());

        var saved = await AddQuoteAsync(f, q => OutboxMessage.ForQuoteCreated(q, Start, "trace"));

        // Both directions of the relationship, loaded with Include.
        var quote = await f.WithDbAsync(db => db.Quotes.AsNoTracking()
            .Include(q => q.OutboxMessages)
            .SingleAsync(q => q.Id == saved.Id));
        var row = quote.OutboxMessages.Should().ContainSingle().Subject;
        row.QuoteId.Should().Be(saved.Id);
        row.Type.Should().Be(MessageTypes.QuoteCreated);
        row.Status.Should().Be(OutboxMessageStatus.Pending);

        var withQuote = await f.WithDbAsync(db => db.OutboxMessages.AsNoTracking()
            .Include(m => m.Quote)
            .SingleAsync(m => m.Id == row.Id));
        withQuote.Quote!.Id.Should().Be(saved.Id);

        // The payload and the foreign key agree.
        var @event = JsonSerializer.Deserialize<QuoteCreatedV1>(row.Payload, MessageJson.Options)!;
        @event.QuoteId.Should().Be(saved.Id);
        @event.EventId.Should().Be(row.Id);
    }

    [Fact]
    public async Task AddAsync_WhenTheOutboxInsertFails_TheQuoteIsRolledBackToo()
    {
        await using var f = new SqliteMessagingFixture(new CapturingEmailSender());
        var (_, existing) = await f.AddQuoteWithEventAsync("1");
        var quotesBefore = await f.WithDbAsync(db => db.Quotes.CountAsync());

        // The second INSERT (outbox) breaks the primary key: a real database
        // failure between the two writes.
        var add = async () => await AddQuoteAsync(f, q =>
        {
            var message = OutboxMessage.ForQuoteCreated(q, Start, "trace");
            typeof(OutboxMessage).GetProperty(nameof(OutboxMessage.Id))!.SetValue(message, existing.Id);
            return message;
        });
        await add.Should().ThrowAsync<DbUpdateException>();

        (await f.WithDbAsync(db => db.Quotes.CountAsync())).Should().Be(quotesBefore,
            "the quote INSERT was rolled back with the failed outbox INSERT");
        (await f.WithDbAsync(db => db.OutboxMessages.CountAsync())).Should().Be(1);
    }

    [Fact]
    public async Task AddAsync_WhenBuildingTheEventThrows_TheQuoteIsRolledBack()
    {
        await using var f = new SqliteMessagingFixture(new CapturingEmailSender());

        var add = async () => await AddQuoteAsync(f, _ => throw new InvalidOperationException("crash between the two INSERTs"));
        await add.Should().ThrowAsync<InvalidOperationException>();

        (await f.WithDbAsync(db => db.Quotes.IgnoreQueryFilters().CountAsync())).Should().Be(0);
        (await f.WithDbAsync(db => db.OutboxMessages.CountAsync())).Should().Be(0);
    }

    [Fact]
    public async Task Database_RefusesAnOutboxRowForAQuoteThatDoesNotExist()
    {
        await using var f = new SqliteMessagingFixture(new CapturingEmailSender());
        var quote = await f.WithDbAsync(async db =>
        {
            var q = Quote.Create("Author", "Text", "1", Start).Value!;
            db.Quotes.Add(q);
            await db.SaveChangesAsync();
            return q;
        });
        await f.WithDbAsync(db => db.Database.ExecuteSqlAsync($"DELETE FROM Quotes WHERE Id = {quote.Id}"));

        var insert = async () => await f.WithDbAsync(async db =>
        {
            db.OutboxMessages.Add(OutboxMessage.ForQuoteCreated(quote, Start, null));
            return await db.SaveChangesAsync();
        });

        (await insert.Should().ThrowAsync<DbUpdateException>())
            .WithInnerException<Microsoft.Data.Sqlite.SqliteException>()
            .Which.Message.Should().Contain("FOREIGN KEY");
    }

    [Fact]
    public async Task Database_WillNotDeleteAQuoteThatHasOutboxEvents()
    {
        // OnDelete Restrict: event history is never removed by a quote delete
        // (quotes are only soft-deleted by the app anyway).
        await using var f = new SqliteMessagingFixture(new CapturingEmailSender());
        var (quote, _) = await f.AddQuoteWithEventAsync("1");

        var delete = async () => await f.WithDbAsync(db =>
            db.Database.ExecuteSqlAsync($"DELETE FROM Quotes WHERE Id = {quote.Id}"));

        await delete.Should().ThrowAsync<Microsoft.Data.Sqlite.SqliteException>()
            .Where(e => e.Message.Contains("FOREIGN KEY"));
    }

    [Fact]
    public void Quote_JsonResponse_DoesNotIncludeItsOutboxEvents()
    {
        var quote = Quote.Create("Author", "Text", "1", Start).Value!;

        var json = JsonSerializer.Serialize(quote, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        json.Should().NotContain("outboxMessages");
    }

    private static async Task<Quote> AddQuoteAsync(SqliteMessagingFixture f, Func<Quote, OutboxMessage> createEvent)
    {
        await using var scope = f.Services.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<QuoteRepository>();
        return await repository.AddAsync(
            Quote.Create("Ada Lovelace", "A quote and its event, both or neither.", "1", Start).Value!,
            createEvent,
            CancellationToken.None);
    }
}
