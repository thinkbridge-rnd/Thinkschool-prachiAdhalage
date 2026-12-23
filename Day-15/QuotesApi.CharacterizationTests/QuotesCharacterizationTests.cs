using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Xunit.Abstractions;

namespace QuotesApi.CharacterizationTests;

// Characterization tests: they pin down what the API does today (status,
// content type, JSON shape, validation keys and messages), as observed by
// running it. They describe current behaviour; they do not judge it.
public sealed class QuotesCharacterizationTests : IAsyncLifetime
{
    private readonly QuotesApiFactory _factory = new();
    private readonly ITestOutputHelper _output;
    private HttpClient _client = null!;

    public QuotesCharacterizationTests(ITestOutputHelper output) => _output = output;

    public Task InitializeAsync()
    {
        _client = _factory.CreateClient();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task Get_quotes_page1_size10_returns_200_and_a_json_array_of_quotes()
    {
        // Arrange: the isolated database starts empty, so create one quote
        // through the API itself (login + POST) to have an element to inspect.
        await SignInAsync();
        var created = await SendJsonAsync(HttpMethod.Post, "/api/quotes",
            """{"author":"Ada Lovelace","text":"That brain of mine is something more than merely mortal."}""");
        Assert.Equal(HttpStatusCode.Created, created.Status);

        var response = await SendJsonAsync(HttpMethod.Get, "/api/quotes?page=1&size=10", body: null);

        Assert.Equal(HttpStatusCode.OK, response.Status);
        Assert.Equal("application/json", response.MediaType);

        using var json = JsonDocument.Parse(response.Body);
        Assert.Equal(JsonValueKind.Array, json.RootElement.ValueKind);
        Assert.Equal(1, json.RootElement.GetArrayLength());

        foreach (var quote in json.RootElement.EnumerateArray())
        {
            Assert.Equal(JsonValueKind.Object, quote.ValueKind);
            Assert.Equal(JsonValueKind.Number, quote.GetProperty("id").ValueKind);
            Assert.True(quote.GetProperty("id").TryGetInt32(out _));
            Assert.Equal(JsonValueKind.String, quote.GetProperty("author").ValueKind);
            Assert.Equal(JsonValueKind.String, quote.GetProperty("text").ValueKind);
        }

        var first = json.RootElement[0];
        Assert.Equal("Ada Lovelace", first.GetProperty("author").GetString());
        Assert.Equal("That brain of mine is something more than merely mortal.",
            first.GetProperty("text").GetString());

        // The element is the Quote entity serialized as-is: these are all the
        // properties it actually has today, in camelCase.
        Assert.Equal(
            new[] { "id", "ownerId", "author", "text", "isDeleted", "createdAt" },
            first.EnumerateObject().Select(p => p.Name).ToArray());
    }

    [Fact]
    public async Task Post_quotes_blank_author_and_text_returns_400_validation_problem_with_both_keys()
    {
        await SignInAsync();

        var response = await SendJsonAsync(HttpMethod.Post, "/api/quotes",
            """{"author":"   ","text":""}""");

        Assert.Equal(HttpStatusCode.BadRequest, response.Status);
        Assert.Equal("application/problem+json", response.MediaType);

        using var json = JsonDocument.Parse(response.Body);
        var root = json.RootElement;
        Assert.Equal("https://tools.ietf.org/html/rfc9110#section-15.5.1", root.GetProperty("type").GetString());
        Assert.Equal("One or more validation errors occurred.", root.GetProperty("title").GetString());
        Assert.Equal(400, root.GetProperty("status").GetInt32());

        var errors = root.GetProperty("errors");
        Assert.Equal(new[] { "author", "text" }, errors.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(new[] { "Author is required." }, Strings(errors.GetProperty("author")));
        Assert.Equal(new[] { "Quote text is required." }, Strings(errors.GetProperty("text")));
    }

    // Second validation layer: the request passes QuoteRequestValidator, then
    // Quote.Create rejects the trimmed length. Only the first failing field
    // is reported (author is checked before text).
    [Theory]
    [InlineData("author", 201, "Author must be between 1 and 200 characters.")]
    [InlineData("text", 1001, "Quote text must be between 1 and 1000 characters.")]
    public async Task Post_quotes_too_long_field_returns_400_validation_problem_with_that_key(
        string field, int length, string expectedMessage)
    {
        await SignInAsync();
        var tooLong = new string('a', length);
        var body = field == "author"
            ? $$"""{"author":"{{tooLong}}","text":"Valid text"}"""
            : $$"""{"author":"Valid author","text":"{{tooLong}}"}""";

        var response = await SendJsonAsync(HttpMethod.Post, "/api/quotes", body);

        Assert.Equal(HttpStatusCode.BadRequest, response.Status);
        Assert.Equal("application/problem+json", response.MediaType);

        using var json = JsonDocument.Parse(response.Body);
        var errors = json.RootElement.GetProperty("errors");
        Assert.Equal(new[] { field }, errors.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(new[] { expectedMessage }, Strings(errors.GetProperty(field)));
    }

    // Establishes that authentication is required, and what happens without it.
    [Fact]
    public async Task Post_quotes_without_token_returns_401_with_empty_body()
    {
        var response = await SendJsonAsync(HttpMethod.Post, "/api/quotes",
            """{"author":"   ","text":""}""");

        Assert.Equal(HttpStatusCode.Unauthorized, response.Status);
        Assert.Equal("", response.Body);
    }

    private async Task SignInAsync()
    {
        var login = await SendJsonAsync(HttpMethod.Post, "/api/auth/login",
            """{"email":"test@example.com","password":"TestPassword123!"}""", logBody: false);
        Assert.Equal(HttpStatusCode.OK, login.Status);

        using var json = JsonDocument.Parse(login.Body);
        var token = json.RootElement.GetProperty("access_token").GetString();
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }

    private async Task<(HttpStatusCode Status, string? MediaType, string Body)> SendJsonAsync(
        HttpMethod method, string url, string? body, bool logBody = true)
    {
        using var request = new HttpRequestMessage(method, url);
        if (body is not null)
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");

        using var response = await _client.SendAsync(request);
        var responseBody = await response.Content.ReadAsStringAsync();
        var mediaType = response.Content.Headers.ContentType?.MediaType;

        _output.WriteLine($"{method} {url}");
        if (body is not null)
            _output.WriteLine($"  request:  {(body.Length > 200 ? body[..120] + "...(truncated)" : body)}");
        _output.WriteLine($"  response: {(int)response.StatusCode} {response.StatusCode}; Content-Type: {response.Content.Headers.ContentType}");
        _output.WriteLine(logBody ? $"  body:     {responseBody}" : "  body:     (tokens, not logged)");
        return (response.StatusCode, mediaType, responseBody);
    }

    private static string[] Strings(JsonElement array) =>
        array.EnumerateArray().Select(e => e.GetString()!).ToArray();
}
