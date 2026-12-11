using System.Net;
using FluentAssertions;

namespace QuotesApi.Tests;

[Collection(SqlServerFixture.CollectionName)]
public class HealthEndpointTests
{
    [Fact]
    public async Task GetHealth_WithoutAuthentication_Returns200Healthy()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/health");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Be("Healthy");
    }
}
