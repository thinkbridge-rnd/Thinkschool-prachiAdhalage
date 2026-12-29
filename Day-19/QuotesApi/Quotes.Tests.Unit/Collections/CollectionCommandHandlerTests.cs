using FluentAssertions;
using NSubstitute;
using QuotesApi;
using QuotesApi.Collections;
using QuotesApi.Collections.Commands;
using QuotesApi.Common;
using QuotesApi.Models;

namespace Quotes.Tests.Unit.Collections;

/// <summary>
/// Day 12 write side: each command handler is tested in isolation with fake
/// repositories, so these tests need no database and no HTTP pipeline.
/// </summary>
public class CollectionCommandHandlerTests
{
    private static readonly DateTimeOffset FixedTime =
        new(2026, 12, 19, 9, 30, 0, TimeSpan.Zero);

    private readonly ICollectionRepository _collections =
        Substitute.For<ICollectionRepository>();

    private readonly IQuoteRepository _quotes =
        Substitute.For<IQuoteRepository>();

    private readonly FakeClock _clock = new() { UtcNow = FixedTime };

    // ---------- CreateCollection ----------

    [Fact]
    public async Task CreateCollection_WithValidValues_AddsCollectionAndReturnsOk()
    {
        var handler = new CreateCollectionHandler(_collections);

        var result = await handler.Handle(
            new CreateCollectionCommand("  Favourites  ", 7),
            CancellationToken.None);

        result.Status.Should().Be(CommandStatus.Ok);
        await _collections.Received(1).AddAsync(
            Arg.Is<Collection>(c => c.Name == "Favourites" && c.OwnerId == 7),
            Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("ab", 1)]          // name too short
    [InlineData("Valid name", 0)]  // owner must be positive
    public async Task CreateCollection_BreakingARule_ReturnsInvalidAndSavesNothing(
        string name,
        int ownerId)
    {
        var handler = new CreateCollectionHandler(_collections);

        var result = await handler.Handle(
            new CreateCollectionCommand(name, ownerId),
            CancellationToken.None);

        result.Status.Should().Be(CommandStatus.Invalid);
        result.Title.Should().Be("Collection rule violated.");
        await _collections.DidNotReceiveWithAnyArgs().AddAsync(default!, default);
    }

    // ---------- AddQuoteToCollection ----------

    [Fact]
    public async Task AddQuote_WhenCollectionDoesNotExist_ReturnsNotFound()
    {
        var handler = CreateAddHandler();

        var result = await handler.Handle(
            new AddQuoteToCollectionCommand(99, 1),
            CancellationToken.None);

        result.Status.Should().Be(CommandStatus.NotFound);
        result.Title.Should().Be("Collection not found.");
        result.Detail.Should().Be("Collection 99 does not exist.");
        await _quotes.DidNotReceiveWithAnyArgs().GetByIdAsync(default, default);
    }

    [Fact]
    public async Task AddQuote_WhenQuoteDoesNotExist_ReturnsNotFoundAndSavesNothing()
    {
        var collection = GivenCollection(1);
        var handler = CreateAddHandler();

        var result = await handler.Handle(
            new AddQuoteToCollectionCommand(1, 42),
            CancellationToken.None);

        result.Status.Should().Be(CommandStatus.NotFound);
        result.Title.Should().Be("Quote not found.");
        result.Detail.Should().Be("Quote 42 does not exist.");
        collection.Items.Should().BeEmpty();
        await _collections.DidNotReceiveWithAnyArgs().UpdateAsync(default!, default);
    }

    [Fact]
    public async Task AddQuote_WithExistingQuote_AddsItemAtClockTimeAndSaves()
    {
        var collection = GivenCollection(1);
        GivenQuote(42);
        var handler = CreateAddHandler();

        var result = await handler.Handle(
            new AddQuoteToCollectionCommand(1, 42),
            CancellationToken.None);

        result.Status.Should().Be(CommandStatus.Ok);
        collection.Items.Should().ContainSingle()
            .Which.Should().Be(new CollectionItem(42, FixedTime));
        await _collections.Received(1).UpdateAsync(
            collection, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AddQuote_WhenQuoteIsAlreadyInCollection_ReturnsInvalidAndSavesNothing()
    {
        var collection = GivenCollection(1);
        collection.AddItem(42, FixedTime);
        GivenQuote(42);
        var handler = CreateAddHandler();

        var result = await handler.Handle(
            new AddQuoteToCollectionCommand(1, 42),
            CancellationToken.None);

        result.Status.Should().Be(CommandStatus.Invalid);
        result.Detail.Should().Be("This quote already exists in the collection.");
        await _collections.DidNotReceiveWithAnyArgs().UpdateAsync(default!, default);
    }

    [Fact]
    public async Task AddQuote_WhenCollectionIsFull_ReturnsInvalid()
    {
        var collection = GivenCollection(1);
        for (var quoteId = 1; quoteId <= Collection.MaxItems; quoteId++)
            collection.AddItem(quoteId, FixedTime);
        GivenQuote(1000);
        var handler = CreateAddHandler();

        var result = await handler.Handle(
            new AddQuoteToCollectionCommand(1, 1000),
            CancellationToken.None);

        result.Status.Should().Be(CommandStatus.Invalid);
        collection.Items.Should().HaveCount(Collection.MaxItems);
    }

    // ---------- RemoveQuoteFromCollection ----------

    [Fact]
    public async Task RemoveQuote_WhenCollectionDoesNotExist_ReturnsNotFound()
    {
        var handler = new RemoveQuoteFromCollectionHandler(_collections);

        var result = await handler.Handle(
            new RemoveQuoteFromCollectionCommand(99, 1),
            CancellationToken.None);

        result.Status.Should().Be(CommandStatus.NotFound);
        result.Title.Should().Be("Collection not found.");
    }

    [Fact]
    public async Task RemoveQuote_WhenQuoteIsNotInCollection_ReturnsNotFoundAndSavesNothing()
    {
        GivenCollection(1);
        var handler = new RemoveQuoteFromCollectionHandler(_collections);

        var result = await handler.Handle(
            new RemoveQuoteFromCollectionCommand(1, 42),
            CancellationToken.None);

        result.Status.Should().Be(CommandStatus.NotFound);
        result.Title.Should().Be("Quote not in collection.");
        await _collections.DidNotReceiveWithAnyArgs().UpdateAsync(default!, default);
    }

    [Fact]
    public async Task RemoveQuote_WhenQuoteIsInCollection_RemovesItAndSaves()
    {
        var collection = GivenCollection(1);
        collection.AddItem(42, FixedTime);
        var handler = new RemoveQuoteFromCollectionHandler(_collections);

        var result = await handler.Handle(
            new RemoveQuoteFromCollectionCommand(1, 42),
            CancellationToken.None);

        result.Status.Should().Be(CommandStatus.Ok);
        collection.Items.Should().BeEmpty();
        await _collections.Received(1).UpdateAsync(
            collection, Arg.Any<CancellationToken>());
    }

    // ---------- DeleteCollection ----------

    [Fact]
    public async Task DeleteCollection_WhenCollectionDoesNotExist_ReturnsNotFound()
    {
        var handler = new DeleteCollectionHandler(_collections);

        var result = await handler.Handle(
            new DeleteCollectionCommand(99),
            CancellationToken.None);

        result.Status.Should().Be(CommandStatus.NotFound);
        await _collections.DidNotReceiveWithAnyArgs().DeleteAsync(default!, default);
    }

    [Fact]
    public async Task DeleteCollection_WhenCollectionExists_DeletesIt()
    {
        var collection = GivenCollection(1);
        var handler = new DeleteCollectionHandler(_collections);

        var result = await handler.Handle(
            new DeleteCollectionCommand(1),
            CancellationToken.None);

        result.Status.Should().Be(CommandStatus.Ok);
        await _collections.Received(1).DeleteAsync(
            collection, Arg.Any<CancellationToken>());
    }

    // ---------- helpers ----------

    private AddQuoteToCollectionHandler CreateAddHandler() =>
        new(_collections, _quotes, _clock);

    private Collection GivenCollection(int id)
    {
        var collection = new Collection("Test collection", 1);
        _collections.GetByIdAsync(id, Arg.Any<CancellationToken>())
            .Returns(collection);
        return collection;
    }

    private void GivenQuote(int id)
    {
        var quote = Quote.Create("Author", "Text", "owner-1", FixedTime).Value!;
        _quotes.GetByIdAsync(id, Arg.Any<CancellationToken>())
            .Returns(quote);
    }
}
