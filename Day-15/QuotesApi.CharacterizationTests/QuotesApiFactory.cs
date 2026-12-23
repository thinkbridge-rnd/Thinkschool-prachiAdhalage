using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace QuotesApi.CharacterizationTests;

// Hosts the real QuotesApi (Program.cs unchanged: real routing, auth, JWT,
// validation, EF Core, SQLite migrations) and sends real HTTP requests to it
// through the in-memory TestServer. Nothing in the endpoint path is mocked.
//
// Isolation: each factory gets its own temporary SQLite file, so the
// developer database (Day-12/piece2/QuotesApi/quotes.db) is never touched.
// The API's own startup migrations create the schema, and its Development
// startup code seeds the test user (test@example.com / TestPassword123!).
public sealed class QuotesApiFactory : WebApplicationFactory<Program>
{
    // Obviously fake key (>= 32 bytes, as JwtOptions requires). The real key
    // lives in User Secrets and is not needed for these tests.
    private const string TestSigningKey =
        "day15-characterization-signing-key-not-a-secret";

    private readonly string _databasePath = Path.Combine(
        Path.GetTempPath(), $"quotes-characterization-{Guid.NewGuid():N}.db");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("Database:Provider", "Sqlite");
        builder.UseSetting("ConnectionStrings:QuotesDb", $"Data Source={_databasePath};Pooling=False");
        builder.UseSetting("Jwt:SigningKey", TestSigningKey);
        // Keep the run local even if User Secrets configure exporters.
        builder.UseSetting("APPLICATIONINSIGHTS_CONNECTION_STRING", "");
        builder.UseSetting("OpenTelemetry:Otlp:Endpoint", "");
        builder.UseSetting("OTEL_EXPORTER_OTLP_ENDPOINT", "");
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        if (File.Exists(_databasePath))
            File.Delete(_databasePath);
    }
}
