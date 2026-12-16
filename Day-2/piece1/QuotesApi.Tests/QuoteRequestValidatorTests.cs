using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using QuotesApi.Validation;

namespace QuotesApi.Tests;

public class QuoteRequestValidatorTests
{
    private readonly QuoteRequestValidator _validator = new();

    [Fact]
    public void Validate_WithAuthorAndText_ReturnsNoErrors()
    {
        var errors = _validator.Validate(new CreateQuoteRequest("Author", "Text"));

        Assert.Empty(errors);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", "")]
    [InlineData("   ", "   ")]
    public void Validate_WithMissingAuthorAndText_ReturnsBothErrors(
        string? author, string? text)
    {
        var errors = _validator.Validate(new CreateQuoteRequest(author, text));

        Assert.Equal(["Author is required."], errors["author"]);
        Assert.Equal(["Quote text is required."], errors["text"]);
    }

    [Fact]
    public async Task Validator_IsRegisteredAsTransient()
    {
        await using var factory = new TestWebApplicationFactory();

        var first = factory.Services.GetRequiredService<IQuoteRequestValidator>();
        var second = factory.Services.GetRequiredService<IQuoteRequestValidator>();

        Assert.IsType<QuoteRequestValidator>(first);
        Assert.NotSame(first, second);
    }

    [Fact]
    public async Task PostQuote_WithMissingAuthor_ReturnsValidationProblemFromInjectedValidator()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateClient();

        using var response = await client.PostAsJsonAsync(
            "/api/quotes", new CreateQuoteRequest("", "Quote text"));
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True(body.GetProperty("errors").TryGetProperty("author", out _));
    }
}
