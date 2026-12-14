## 1. WebApplicationFactory subclass

```csharp
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using QuotesApi.Collections;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using QuotesApi.Data;
using QuotesApi.Common;
using Microsoft.AspNetCore.TestHost;
namespace QuotesApi.Tests;

public class TestWebApplicationFactory
    : WebApplicationFactory<Program>
{
    private readonly bool _useTestAuthentication;
    private readonly bool _useBlockingCollectionRepository;
    private readonly IClock _clock;
    private readonly string _connectionString;
    private readonly SqliteConnection _keepAliveConnection;

    public TestWebApplicationFactory(
        bool useTestAuthentication = false,
        bool useBlockingCollectionRepository = false,
        IClock? clockOverride = null)
    {
        _useTestAuthentication = useTestAuthentication;
        _useBlockingCollectionRepository = useBlockingCollectionRepository;
        _clock = clockOverride ?? new FakeClock
        {
            UtcNow = DateTimeOffset.UtcNow
        };
        _connectionString =
            $"Data Source=quotes-tests-{Guid.NewGuid():N};Mode=Memory;Cache=Shared;Pooling=False";
        _keepAliveConnection = new SqliteConnection(_connectionString);
        _keepAliveConnection.Open();
    }

    public BlockingCollectionRepository BlockingRepository { get; } =
        new();

    protected override void ConfigureWebHost(
        IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("Jwt:RefreshTokenDays", "7");

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<DbContextOptions<QuotesDbContext>>();
            services.RemoveAll<QuotesDbContext>();
            services.AddDbContext<QuotesDbContext>(options =>
                options.UseSqlite(_connectionString));

            if (_useBlockingCollectionRepository)
            {
                services.RemoveAll<ICollectionRepository>();
                services.AddSingleton<ICollectionRepository>(
                    BlockingRepository);
            }

            services.RemoveAll<IClock>();
            services.AddSingleton(_clock);

            if (!_useTestAuthentication)
                return;

            services.AddAuthentication()
                .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(
                    TestAuthHandler.SchemeName, _ => { });

            // Authorization policies are untouched; only the identity source changes.
            services.PostConfigure<AuthenticationOptions>(options =>
            {
                options.DefaultScheme = TestAuthHandler.SchemeName;
                options.DefaultAuthenticateScheme = TestAuthHandler.SchemeName;
                options.DefaultChallengeScheme = TestAuthHandler.SchemeName;
                options.DefaultForbidScheme = TestAuthHandler.SchemeName;
            });
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        _keepAliveConnection.Dispose();
    }
}
```

## 2. Happy-path integration test

```csharp
[Fact]
public async Task CreateCollection_WithValidRequest_PersistsCollection()
{
    await using var factory = new TestWebApplicationFactory();
    using var client = factory.CreateClient();

    using var response = await client.PostAsJsonAsync(
        "/api/collections",
        new CreateCollectionRequest("Created collection", 17));
    var body = await response.Content.ReadFromJsonAsync<JsonElement>();

    response.StatusCode.Should().Be(HttpStatusCode.Created);
    body.GetProperty("name").GetString().Should().Be("Created collection");
    body.GetProperty("ownerId").GetInt32().Should().Be(17);

    using var scope = factory.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
    var persisted = await db.Collections.SingleAsync();
    persisted.Name.Should().Be("Created collection");
    persisted.OwnerId.Should().Be(17);
}
```

## 3. Error-path integration test

```csharp
[Theory]
[InlineData("", 1)]
[InlineData("Valid name", 0)]
public async Task CreateCollection_WithInvalidValues_ReturnsValidationProblem(
    string name,
    int ownerId)
{
    await using var factory = new TestWebApplicationFactory();
    using var client = factory.CreateClient();

    using var response = await client.PostAsJsonAsync(
        "/api/collections", new CreateCollectionRequest(name, ownerId));
    using var body = await response.Content.ReadFromJsonAsync<JsonDocument>();

    response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    response.Content.Headers.ContentType!.MediaType
        .Should().Be("application/problem+json");
    body!.RootElement.GetProperty("status").GetInt32().Should().Be(400);
    body.RootElement.GetProperty("title").GetString().Should().NotBeNullOrWhiteSpace();
    body.RootElement.GetProperty("type").GetString().Should().NotBeNullOrWhiteSpace();
    body.RootElement.GetProperty("errors")
        .TryGetProperty("collection", out _).Should().BeTrue();
}
```

## 4. Actual integration test output

```text
Passed!  - Failed:     0, Passed:    50, Skipped:     0, Total:    50, Duration: 13 s - Quotes.Tests.Integration.dll (net10.0)
```
