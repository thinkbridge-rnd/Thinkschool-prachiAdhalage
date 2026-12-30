using FluentAssertions;
using QuotesApi.Collections;

namespace Quotes.Tests.Unit.Domain;

public class CollectionTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("ab")]
    public void Constructor_WithInvalidName_ThrowsCollectionDomainException(string? name)
    {
        var act = () => new Collection(name!, 1);

        act.Should().Throw<CollectionDomainException>();
    }

    [Theory]
    [InlineData(3)]
    [InlineData(80)]
    public void Constructor_WithNameAtValidBoundary_CreatesCollection(int nameLength)
    {
        var name = new string('C', nameLength);

        var collection = new Collection(name, 1);

        collection.Name.Should().Be(name);
    }

    [Fact]
    public void Constructor_WithNameOverMaximumLength_ThrowsCollectionDomainException()
    {
        var name = new string('C', 81);

        var act = () => new Collection(name, 1);

        act.Should().Throw<CollectionDomainException>();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Constructor_WithInvalidOwnerId_ThrowsCollectionDomainException(int ownerId)
    {
        var act = () => new Collection("Valid name", ownerId);

        act.Should().Throw<CollectionDomainException>();
    }

    [Fact]
    public void Constructor_WithValidInput_CreatesEmptyCollection()
    {
        var collection = new Collection("Valid name", 1);

        collection.Name.Should().Be("Valid name");
        collection.OwnerId.Should().Be(1);
        collection.Items.Should().BeEmpty();
    }

    [Fact]
    public void Rename_WithValidName_UpdatesName()
    {
        var collection = new Collection("Old name", 1);

        collection.Rename("New name");

        collection.Name.Should().Be("New name");
    }

    [Theory]
    [InlineData("")]
    [InlineData("ab")]
    [InlineData("   ")]
    public void Rename_WithInvalidName_ThrowsAndPreservesPreviousName(string name)
    {
        var collection = new Collection("Old name", 1);

        var act = () => collection.Rename(name);

        act.Should().Throw<CollectionDomainException>();
        collection.Name.Should().Be("Old name");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void AddItem_WithInvalidQuoteId_ThrowsCollectionDomainException(int quoteId)
    {
        var collection = new Collection("Valid name", 1);

        var act = () => collection.AddItem(quoteId, DateTimeOffset.UnixEpoch);

        act.Should().Throw<CollectionDomainException>();
    }

    [Fact]
    public void AddItem_WithDuplicateQuoteId_ThrowsCollectionDomainException()
    {
        var collection = new Collection("Valid name", 1);
        collection.AddItem(1, DateTimeOffset.UnixEpoch);

        var act = () => collection.AddItem(1, DateTimeOffset.UnixEpoch.AddDays(1));

        act.Should().Throw<CollectionDomainException>();
    }

    [Fact]
    public void AddItem_WithFiftyItems_AllowsTheMaximum()
    {
        var collection = new Collection("Valid name", 1);

        for (var quoteId = 1; quoteId <= 50; quoteId++)
            collection.AddItem(quoteId, DateTimeOffset.UnixEpoch);

        collection.Items.Should().HaveCount(50);
    }

    [Fact]
    public void AddItem_WithFiftyFirstItem_ThrowsCollectionDomainException()
    {
        var collection = new Collection("Valid name", 1);
        for (var quoteId = 1; quoteId <= 50; quoteId++)
            collection.AddItem(quoteId, DateTimeOffset.UnixEpoch);

        var act = () => collection.AddItem(51, DateTimeOffset.UnixEpoch);

        act.Should().Throw<CollectionDomainException>();
    }

    [Fact]
    public void AddItem_WithTimestamp_PreservesTimestamp()
    {
        var addedAt = new DateTimeOffset(2026, 12, 9, 10, 30, 0, TimeSpan.Zero);
        var collection = new Collection("Valid name", 1);

        collection.AddItem(1, addedAt);

        collection.Items.Should().ContainSingle()
            .Which.AddedAt.Should().Be(addedAt);
    }

    [Fact]
    public void RemoveItem_WithExistingQuoteId_RemovesOnlyThatItem()
    {
        var collection = new Collection("Valid name", 1);
        collection.AddItem(1, DateTimeOffset.UnixEpoch);
        collection.AddItem(2, DateTimeOffset.UnixEpoch);

        collection.RemoveItem(1);

        collection.Items.Should().ContainSingle()
            .Which.QuoteId.Should().Be(2);
    }

    [Fact]
    public void RemoveItem_WithMissingQuoteId_ThrowsCollectionItemNotFoundException()
    {
        var collection = new Collection("Valid name", 1);

        var act = () => collection.RemoveItem(99);

        act.Should().Throw<CollectionItemNotFoundException>();
    }
}
