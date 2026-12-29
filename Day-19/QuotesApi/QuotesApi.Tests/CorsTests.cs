using System.Net;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using QuotesApi;
using QuotesApi.Models;

namespace QuotesApi.Tests;

// Day 17: the Angular app on Azure Static Web Apps calls the API from another
// origin. These tests pin the CORS behaviour the browser depends on.
[Collection("SqlServer")]
public class CorsTests
{
    private const string AllowedOrigin = "https://quotes-ui.example.azurestaticapps.net";
    private const string OtherOrigin = "https://evil.example";

    private static HttpClient CreateClient(
        TestWebApplicationFactory factory,
        Action<IServiceCollection>? services = null) =>
        factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Cors:AllowedOrigins:0", AllowedOrigin);
            if (services is not null)
                builder.ConfigureTestServices(services);
        }).CreateClient();

    private static HttpRequestMessage Get(string url, string origin)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("Origin", origin);
        return request;
    }

    [Fact]
    public async Task Get_FromAllowedOrigin_ReturnsAllowOriginHeader()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = CreateClient(factory);

        using var response = await client.SendAsync(Get("/api/quotes?page=1&size=10", AllowedOrigin));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.GetValues("Access-Control-Allow-Origin").Should().Equal(AllowedOrigin);
    }

    [Fact]
    public async Task Get_FromOtherOrigin_HasNoAllowOriginHeader()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = CreateClient(factory);

        using var response = await client.SendAsync(Get("/api/quotes?page=1&size=10", OtherOrigin));

        response.Headers.Contains("Access-Control-Allow-Origin").Should().BeFalse();
    }

    [Fact]
    public async Task Preflight_ForAuthorizedPost_IsAnsweredWithoutAToken()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = CreateClient(factory);
        using var request = new HttpRequestMessage(HttpMethod.Options, "/api/quotes");
        request.Headers.Add("Origin", AllowedOrigin);
        request.Headers.Add("Access-Control-Request-Method", "POST");
        request.Headers.Add("Access-Control-Request-Headers", "authorization,content-type");

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        response.Headers.GetValues("Access-Control-Allow-Origin").Should().Equal(AllowedOrigin);
        string.Join(",", response.Headers.GetValues("Access-Control-Allow-Headers"))
            .ToLowerInvariant().Should().Contain("authorization").And.Contain("content-type");
        string.Join(",", response.Headers.GetValues("Access-Control-Allow-Methods")).Should().Contain("POST");
    }

    // A server error must still carry the CORS header. Without it the browser
    // hides the 500 and the app reports "cannot reach the API" instead of a
    // server error.
    [Fact]
    public async Task ServerError_FromAllowedOrigin_KeepsAllowOriginHeader()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = CreateClient(factory, services =>
        {
            services.RemoveAll<IQuoteRepository>();
            services.AddScoped<IQuoteRepository, ThrowingQuoteRepository>();
        });

        using var response = await client.SendAsync(Get("/api/quotes/1", AllowedOrigin));

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        response.Headers.GetValues("Access-Control-Allow-Origin").Should().Equal(AllowedOrigin);
    }

    private sealed class ThrowingQuoteRepository : IQuoteRepository
    {
        public Task<IReadOnlyList<Quote>> GetPageAsync(int page, int size, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Simulated failure");

        public Task<Quote?> GetByIdAsync(int id, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Simulated failure");

        public Task<Quote> AddAsync(Quote quote, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Simulated failure");

        public Task<Quote> AddAsync(Quote quote, Func<Quote, QuotesApi.Messaging.OutboxMessage>? createEvent, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Simulated failure");

        public Task<bool> DeleteAsync(int id, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Simulated failure");
    }
}
