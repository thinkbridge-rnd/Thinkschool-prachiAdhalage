using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using Azure.Core;
using Azure.Identity;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace QuotesGateway.Tests;

/// <summary>
/// The real gateway pipeline (CORS, token middleware, YARP transforms) in
/// front of a real HTTP stub that records what the Quotes API would receive.
/// Only the Managed Identity endpoint is faked (FakeCredential).
/// </summary>
public sealed class GatewayTests : IAsyncLifetime
{
    private const string SwaOrigin = "https://swa.example";
    private const string MiToken = "fake-mi-token";
    private readonly StubUpstream _upstream = new();
    private readonly FakeCredential _credential = new();
    private WebApplicationFactory<Program> _gateway = null!;

    public async Task InitializeAsync()
    {
        await _upstream.StartAsync();
        _gateway = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Gateway:UpstreamAddress", _upstream.Address);
            builder.UseSetting("Gateway:TokenScope", "api://quotes-api-test/.default");
            builder.UseSetting("Gateway:AllowedOrigins:0", SwaOrigin);
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<TokenCredential>();
                services.AddSingleton<TokenCredential>(_credential);
            });
        });
    }

    public async Task DisposeAsync()
    {
        await _gateway.DisposeAsync();
        await _upstream.DisposeAsync();
    }

    [Fact]
    public async Task ForwardsWithManagedIdentityToken_AndMovesUserTokenToUserHeader()
    {
        using var client = _gateway.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/quotes?page=1&size=10");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "user-jwt");

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Be("[]");
        var seen = _upstream.Requests.Single();
        seen.PathAndQuery.Should().Be("/api/quotes?page=1&size=10");
        seen.Authorization.Should().Be($"Bearer {MiToken}");
        seen.UserAuthorization.Should().Be("Bearer user-jwt");
    }

    [Fact]
    public async Task AnonymousCall_StillCarriesManagedIdentityToken_AndNoUserHeader()
    {
        using var client = _gateway.CreateClient();

        using var response = await client.GetAsync("/api/quotes/3");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var seen = _upstream.Requests.Single();
        seen.Authorization.Should().Be($"Bearer {MiToken}");
        seen.UserAuthorization.Should().BeNull();
    }

    [Fact]
    public async Task UserHeaderSentByTheClient_IsDropped()
    {
        using var client = _gateway.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/quotes");
        request.Headers.TryAddWithoutValidation("X-User-Authorization", "Bearer spoofed");

        using var response = await client.SendAsync(request);

        _upstream.Requests.Single().UserAuthorization.Should().BeNull();
    }

    [Fact]
    public async Task PostBodyAndStatus_PassThrough()
    {
        using var client = _gateway.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/quotes")
        {
            Content = new StringContent("{\"author\":\"A\",\"text\":\"T\"}", System.Text.Encoding.UTF8, "application/json")
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "user-jwt");

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        response.Headers.Location!.ToString().Should().Be("/api/quotes/42");
        _upstream.Requests.Single().Body.Should().Be("{\"author\":\"A\",\"text\":\"T\"}");
    }

    [Fact]
    public async Task ManagedIdentityToken_IsCachedAcrossRequests()
    {
        using var client = _gateway.CreateClient();

        for (var i = 0; i < 3; i++)
            (await client.GetAsync("/api/quotes")).Dispose();

        _credential.Calls.Should().Be(1);
        _credential.LastScopes.Should().Equal("api://quotes-api-test/.default");
    }

    [Fact]
    public async Task WhenManagedIdentityIsUnavailable_Returns503_AndDoesNotCallTheApi()
    {
        _credential.Fail = true;
        using var client = _gateway.CreateClient();

        using var response = await client.GetAsync("/api/quotes");

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        _upstream.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task Preflight_FromTheStaticWebApp_IsAnsweredByTheGateway()
    {
        using var client = _gateway.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Options, "/api/quotes");
        request.Headers.Add("Origin", SwaOrigin);
        request.Headers.Add("Access-Control-Request-Method", "POST");
        request.Headers.Add("Access-Control-Request-Headers", "authorization,content-type");

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        response.Headers.GetValues("Access-Control-Allow-Origin").Should().Equal(SwaOrigin);
        _upstream.Requests.Should().BeEmpty();
        _credential.Calls.Should().Be(0);
    }

    [Fact]
    public async Task CorsGet_FromTheStaticWebApp_HasExactlyOneAllowOrigin_AndNoOriginUpstream()
    {
        // The stub answers with its own Access-Control-Allow-Origin, as the API
        // might; the browser must still see exactly one value.
        using var client = _gateway.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/quotes");
        request.Headers.Add("Origin", SwaOrigin);

        using var response = await client.SendAsync(request);

        response.Headers.GetValues("Access-Control-Allow-Origin").Should().Equal(SwaOrigin);
        _upstream.Requests.Single().Origin.Should().BeNull();
    }

    [Fact]
    public async Task CorsGet_FromAnotherOrigin_GetsNoAllowOrigin()
    {
        using var client = _gateway.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/quotes");
        request.Headers.Add("Origin", "https://evil.example");

        using var response = await client.SendAsync(request);

        response.Headers.Contains("Access-Control-Allow-Origin").Should().BeFalse();
    }

    [Fact]
    public async Task Health_DoesNotNeedTheManagedIdentity()
    {
        using var client = _gateway.CreateClient();

        using var response = await client.GetAsync("/health");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        _credential.Calls.Should().Be(0);
    }

    [Fact]
    public async Task PathsOutsideApi_AreNotProxied()
    {
        using var client = _gateway.CreateClient();

        using var response = await client.GetAsync("/admin");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        _upstream.Requests.Should().BeEmpty();
    }

    private sealed class FakeCredential : TokenCredential
    {
        public int Calls;
        public bool Fail;
        public string[] LastScopes = [];

        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            GetTokenAsync(requestContext, cancellationToken).AsTask().GetAwaiter().GetResult();

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Calls);
            LastScopes = requestContext.Scopes;
            if (Fail)
                throw new CredentialUnavailableException("No managed identity endpoint (test).");
            return ValueTask.FromResult(new AccessToken(MiToken, DateTimeOffset.UtcNow.AddHours(1)));
        }
    }

    private sealed record SeenRequest(string PathAndQuery, string? Authorization, string? UserAuthorization, string? Origin, string Body);

    /// <summary>A real HTTP server on a free local port standing in for the Quotes API.</summary>
    private sealed class StubUpstream : IAsyncDisposable
    {
        private WebApplication? _app;
        public ConcurrentQueue<SeenRequest> RequestQueue { get; } = new();
        public IReadOnlyList<SeenRequest> Requests => RequestQueue.ToList();
        public string Address { get; private set; } = string.Empty;

        public async Task StartAsync()
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            _app = builder.Build();
            _app.Run(async context =>
            {
                using var reader = new StreamReader(context.Request.Body);
                var body = await reader.ReadToEndAsync();
                string? Header(string name) => context.Request.Headers.TryGetValue(name, out var v) ? v.ToString() : null;
                RequestQueue.Enqueue(new SeenRequest(
                    context.Request.Path + context.Request.QueryString,
                    Header("Authorization"), Header("X-User-Authorization"), Header("Origin"), body));

                context.Response.Headers["Access-Control-Allow-Origin"] = "*";
                if (HttpMethods.IsPost(context.Request.Method))
                {
                    context.Response.StatusCode = StatusCodes.Status201Created;
                    context.Response.Headers.Location = "/api/quotes/42";
                    return;
                }
                context.Response.ContentType = "application/json";
                await context.Response.WriteAsync("[]");
            });
            await _app.StartAsync();
            Address = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        }

        public async ValueTask DisposeAsync()
        {
            if (_app is not null)
                await _app.DisposeAsync();
        }
    }
}
