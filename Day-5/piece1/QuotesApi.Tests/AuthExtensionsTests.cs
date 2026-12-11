using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using QuotesApi.Auth;

namespace QuotesApi.Tests;

[Collection(SqlServerFixture.CollectionName)]
public class AuthExtensionsTests
{
    [Theory]
    [InlineData("", "password")]
    [InlineData(" ", "password")]
    [InlineData("user@example.com", " ")]
    [InlineData("user@example.com", "")]
    public async Task Login_WithBlankCredential_ReturnsBadRequest(
        string email,
        string password)
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateClient();

        using var response = await client.PostAsJsonAsync(
            "/api/auth/login", new LoginRequest(email, password));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Refresh_WithBlankToken_ReturnsBadRequest()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateClient();

        using var response = await client.PostAsJsonAsync(
            "/api/auth/refresh", new RefreshRequest(" "));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Logout_WithBlankToken_ReturnsBadRequest()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateClient();

        using var response = await client.PostAsJsonAsync(
            "/api/auth/logout", new RefreshRequest(" "));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }
}
