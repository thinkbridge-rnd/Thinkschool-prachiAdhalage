using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using QuotesApi.Collections;
using QuotesApi.Collections.Queries;
using QuotesApi.Data;
using QuotesApi.Models;

namespace Quotes.Tests.Unit.Collections;

/// <summary>
/// Day 12 read side on SQLite (the app's default provider). SQLite cannot
/// ORDER BY a DateTimeOffset column, so this proves the query still
/// translates and that the newest-first order is applied in memory.
/// The SQL Server behaviour is covered by the integration tests.
/// </summary>
public class GetCollectionDetailsHandlerSqliteTests
{
    private static readonly DateTimeOffset T0 =
        new(2026, 12, 19, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Handle_ReturnsDenormalizedItemsNewestFirst_WithoutDeletedQuotes()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<QuotesDbContext>()
            .UseSqlite(connection)
            .Options;

        int collectionId;
        await using (var setup = new QuotesDbContext(options))
        {
            await setup.Database.EnsureCreatedAsync();

            var older = Quote.Create("Seneca", "Older quote", "owner-1", T0).Value!;
            var newer = Quote.Create("Rumi", "Newer quote", "owner-1", T0).Value!;
            var deleted = Quote.Create("Gone", "Deleted quote", "owner-1", T0).Value!;
            setup.Quotes.AddRange(older, newer, deleted);
            await setup.SaveChangesAsync();

            var collection = new Collection("Favourites", 1);
            collection.AddItem(older.Id, T0);
            collection.AddItem(newer.Id, T0.AddMinutes(5));
            collection.AddItem(deleted.Id, T0.AddMinutes(10));
            setup.Collections.Add(collection);
            deleted.Delete();
            await setup.SaveChangesAsync();
            collectionId = collection.Id;
        }

        // Fresh context: nothing cached from the setup, like a real request.
        await using var db = new QuotesDbContext(options);
        var handler = new GetCollectionDetailsHandler(db);

        var result = await handler.Handle(
            new GetCollectionDetailsQuery(collectionId),
            CancellationToken.None);

        result.Should().NotBeNull();
        result!.Name.Should().Be("Favourites");
        result.ItemCount.Should().Be(2);
        result.Items.Select(i => i.Author).Should().Equal("Rumi", "Seneca");
        result.Items[0].Text.Should().Be("Newer quote");
        result.Items[0].AddedAt.Should().Be(T0.AddMinutes(5));
    }

    [Fact]
    public async Task Handle_WithUnknownId_ReturnsNull()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<QuotesDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var db = new QuotesDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var result = await new GetCollectionDetailsHandler(db).Handle(
            new GetCollectionDetailsQuery(12345),
            CancellationToken.None);

        result.Should().BeNull();
    }
}
