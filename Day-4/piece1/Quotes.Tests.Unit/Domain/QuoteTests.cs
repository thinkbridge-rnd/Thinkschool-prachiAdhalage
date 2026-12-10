using FluentAssertions;
using QuotesApi.Models;

namespace Quotes.Tests.Unit.Domain;

public class QuoteTests
{
    private const string OwnerId = "owner-123";

    [Fact]
    public void Create_WithValidInput_ReturnsTrimmedQuote()
    {
        var result = Quote.Create("  Seneca  ", "  Luck is preparation.  ", OwnerId);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().NotBeNull();
        result.Value!.Author.Should().Be("Seneca");
        result.Value.Text.Should().Be("Luck is preparation.");
        result.Value.OwnerId.Should().Be(OwnerId);
        result.Value.IsDeleted.Should().BeFalse();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Create_WithBlankAuthor_ReturnsAuthorError(string? author)
    {
        var result = Quote.Create(author, "Some text", OwnerId);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Field.Should().Be("author");
    }

    [Fact]
    public void Create_WithOneCharacterAuthor_Succeeds()
    {
        var result = Quote.Create("A", "Text", OwnerId);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Author.Should().Be("A");
    }

    [Fact]
    public void Create_WithAuthorAtMaximumLength_Succeeds()
    {
        var author = new string('A', Quote.MaxAuthorLength);

        var result = Quote.Create(author, "Text", OwnerId);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Author.Should().Be(author);
    }

    [Fact]
    public void Create_WithAuthorOverMaximumLength_ReturnsAuthorError()
    {
        var result = Quote.Create(
            new string('A', Quote.MaxAuthorLength + 1),
            "Text",
            OwnerId);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Field.Should().Be("author");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Create_WithBlankText_ReturnsTextError(string? text)
    {
        var result = Quote.Create("Author", text, OwnerId);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Field.Should().Be("text");
    }

    [Fact]
    public void Create_WithOneCharacterText_Succeeds()
    {
        var result = Quote.Create("Author", "T", OwnerId);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Text.Should().Be("T");
    }

    [Fact]
    public void Create_WithTextAtMaximumLength_Succeeds()
    {
        var text = new string('T', Quote.MaxTextLength);

        var result = Quote.Create("Author", text, OwnerId);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Text.Should().Be(text);
    }

    [Fact]
    public void Create_WithTextOverMaximumLength_ReturnsTextError()
    {
        var result = Quote.Create(
            "Author",
            new string('T', Quote.MaxTextLength + 1),
            OwnerId);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Field.Should().Be("text");
    }

    [Fact]
    public void Create_WithBothFieldsInvalid_ReturnsAuthorErrorFirst()
    {
        var result = Quote.Create(null, null, OwnerId);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Field.Should().Be("author");
    }

    [Fact]
    public void Create_WithEmptyOwnerId_SucceedsAndPreservesOwnerId()
    {
        var result = Quote.Create("Author", "Text", string.Empty);

        result.IsSuccess.Should().BeTrue();
        result.Value!.OwnerId.Should().BeEmpty();
    }

    [Fact]
    public void Delete_WhenCalled_SetsIsDeleted()
    {
        var quote = Quote.Create("Author", "Text", OwnerId).Value!;

        quote.Delete();

        quote.IsDeleted.Should().BeTrue();
    }
}
