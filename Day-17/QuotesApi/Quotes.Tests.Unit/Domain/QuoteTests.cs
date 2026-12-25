using FluentAssertions;
using QuotesApi.Models;

namespace Quotes.Tests.Unit.Domain;

public class QuoteTests
{
    private const string OwnerId = "owner-123";
    private static readonly DateTimeOffset Now =
        new(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Create_WithValidInput_ReturnsTrimmedQuote()
    {
        var result = Quote.Create("  Seneca  ", "  Luck is preparation.  ", OwnerId, Now);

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
        var result = Quote.Create(author, "Some text", OwnerId, Now);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Field.Should().Be("author");
    }

    [Fact]
    public void Create_WithOneCharacterAuthor_Succeeds()
    {
        var result = Quote.Create("A", "Text", OwnerId, Now);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Author.Should().Be("A");
    }

    [Fact]
    public void Create_WithAuthorAtMaximumLength_Succeeds()
    {
        var author = new string('A', Quote.MaxAuthorLength);

        var result = Quote.Create(author, "Text", OwnerId, Now);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Author.Should().Be(author);
    }

    [Fact]
    public void Create_WithAuthorOverMaximumLength_ReturnsAuthorError()
    {
        var result = Quote.Create(
            new string('A', Quote.MaxAuthorLength + 1),
            "Text",
            OwnerId,
            Now);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Field.Should().Be("author");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Create_WithBlankText_ReturnsTextError(string? text)
    {
        var result = Quote.Create("Author", text, OwnerId, Now);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Field.Should().Be("text");
    }

    [Fact]
    public void Create_WithOneCharacterText_Succeeds()
    {
        var result = Quote.Create("Author", "T", OwnerId, Now);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Text.Should().Be("T");
    }

    [Fact]
    public void Create_WithTextAtMaximumLength_Succeeds()
    {
        var text = new string('T', Quote.MaxTextLength);

        var result = Quote.Create("Author", text, OwnerId, Now);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Text.Should().Be(text);
    }

    [Fact]
    public void Create_WithTextOverMaximumLength_ReturnsTextError()
    {
        var result = Quote.Create(
            "Author",
            new string('T', Quote.MaxTextLength + 1),
            OwnerId,
            Now);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Field.Should().Be("text");
    }

    [Fact]
    public void Create_WithBothFieldsInvalid_ReturnsAuthorErrorFirst()
    {
        var result = Quote.Create(null, null, OwnerId, Now);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Field.Should().Be("author");
    }

    [Fact]
    public void Create_WithEmptyOwnerId_SucceedsAndPreservesOwnerId()
    {
        var result = Quote.Create("Author", "Text", string.Empty, Now);

        result.IsSuccess.Should().BeTrue();
        result.Value!.OwnerId.Should().BeEmpty();
    }

    [Fact]
    public void Create_WithUtcTime_StoresCreatedAtAsUtc()
    {
        var result = Quote.Create("Author", "Text", OwnerId, Now);

        result.Value!.CreatedAt.Should().Be(new DateTime(2026, 12, 14, 10, 0, 0, DateTimeKind.Utc));
        result.Value.CreatedAt!.Value.Kind.Should().Be(DateTimeKind.Utc);
    }

    [Fact]
    public void Create_WithNonUtcOffset_ConvertsCreatedAtToUtc()
    {
        // 15:30 in India (+05:30) is 10:00 UTC.
        var indiaTime = new DateTimeOffset(2026, 12, 14, 15, 30, 0, TimeSpan.FromHours(5.5));

        var result = Quote.Create("Author", "Text", OwnerId, indiaTime);

        result.Value!.CreatedAt.Should().Be(new DateTime(2026, 12, 14, 10, 0, 0, DateTimeKind.Utc));
        result.Value.CreatedAt!.Value.Kind.Should().Be(DateTimeKind.Utc);
    }

    [Fact]
    public void Delete_WhenCalled_SetsIsDeleted()
    {
        var quote = Quote.Create("Author", "Text", OwnerId, Now).Value!;

        quote.Delete();

        quote.IsDeleted.Should().BeTrue();
    }
}
