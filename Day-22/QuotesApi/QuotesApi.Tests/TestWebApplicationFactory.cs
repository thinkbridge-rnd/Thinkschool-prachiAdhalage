using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using QuotesApi.Collections;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using QuotesApi.Data;
using QuotesApi.Common;
using Microsoft.AspNetCore.TestHost;
using QuotesApi.Notifications;
using QuotesApi.Messaging;
using Microsoft.EntityFrameworkCore.Diagnostics;
namespace QuotesApi.Tests;

public class TestWebApplicationFactory
    : WebApplicationFactory<Program>
{
    private readonly bool _useTestAuthentication;
    private readonly bool _useBlockingCollectionRepository;
    private readonly IClock _clock;
    private readonly string _serverConnectionString;
    private readonly string _databaseName;
    private readonly string _connectionString;
    private bool _databaseDropped;
    private readonly IEmailSender _emailSender;
    private readonly IReadOnlyDictionary<string, string?> _settings;
    private readonly IOutboxFaultInjector? _outboxFaults;
    private readonly IInterceptor[] _dbInterceptors;

    public TestWebApplicationFactory(
        bool useTestAuthentication = false,
        bool useBlockingCollectionRepository = false,
        IClock? clockOverride = null,
        string? serverConnectionString = null,
        IEmailSender? emailSender = null,
        IReadOnlyDictionary<string, string?>? settings = null,
        IOutboxFaultInjector? outboxFaults = null,
        IInterceptor[]? dbInterceptors = null)
    {
        // Day 20: crash points inside the outbox relay, and EF interceptors
        // that make a database write fail, for the crash/rollback tests.
        _outboxFaults = outboxFaults;
        _dbInterceptors = dbInterceptors ?? [];
        // Day 19: extra configuration for one test (e.g. Outbox:RetryBaseDelay).
        _settings = settings ?? new Dictionary<string, string?>();
        // Day 18: tests never send real email. Records every message instead,
        // unless a test supplies its own sender (e.g. one that always fails).
        _emailSender = emailSender ?? EmailSender;
        _useTestAuthentication = useTestAuthentication;
        _useBlockingCollectionRepository = useBlockingCollectionRepository;
        _clock = clockOverride ?? new FakeClock
        {
            UtcNow = DateTimeOffset.UtcNow
        };
        _serverConnectionString = serverConnectionString
            ?? SqlServerFixture.SharedConnectionString
            ?? throw new InvalidOperationException(
                "SQL Server container is not running. Mark the test class with [Collection(\"SqlServer\")].");

        // Every factory gets its own database on the shared container.
        _databaseName = $"quotes_{Guid.NewGuid():N}";
        _connectionString = new SqlConnectionStringBuilder(_serverConnectionString)
        {
            InitialCatalog = _databaseName
        }.ConnectionString;
    }

    public const string TestSigningKey =
        "integration-tests-signing-key-not-a-real-secret";

    public BlockingCollectionRepository BlockingRepository { get; } =
        new();

    public RecordingEmailSender EmailSender { get; } = new();

    protected override void ConfigureWebHost(
        IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        // Tests never depend on a developer's User Secrets or a real key:
        // a fixed, obviously fake signing key is supplied here.
        builder.UseSetting("Jwt:SigningKey", TestSigningKey);
        builder.UseSetting("Jwt:RefreshTokenLifetime", "7.00:00:00");
        // Day 18: never use the developer's User Secrets for email: no Azure
        // Communication Services, no extra dev user with a real mailbox.
        builder.UseSetting("Email:Provider", "Log");
        builder.UseSetting("DevUser:Email", "");
        builder.UseSetting("DevUser:Password", "");
        // Day 19: never the developer's Service Bus: events go straight to the
        // in-process handlers (audit + email), so no Azure is needed.
        builder.UseSetting("Messaging:Transport", "InMemory");
        builder.UseSetting("Outbox:PollInterval", "00:00:01");
        // Day 21: never the developer's Redis: each test host keeps only its own
        // in-memory HybridCache, so tests cannot read each other's cached pages.
        builder.UseSetting("ConnectionStrings:Redis", "");

        foreach (var (key, value) in _settings)
            builder.UseSetting(key, value);

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<DbContextOptions<QuotesDbContext>>();
            // EF 9+ keeps the production UseSqlite callback here; it must go or two providers register.
            services.RemoveAll<IDbContextOptionsConfiguration<QuotesDbContext>>();
            services.RemoveAll<QuotesDbContext>();
            // Migrations live in this assembly, so the SQLite migrations in QuotesApi are never applied.
            services.AddDbContext<QuotesDbContext>(options =>
                options.UseSqlServer(
                    _connectionString,
                    sql => sql.MigrationsAssembly(
                        typeof(TestWebApplicationFactory).Assembly.GetName().Name))
                    .AddInterceptors(_dbInterceptors));

            if (_outboxFaults is not null)
            {
                services.RemoveAll<IOutboxFaultInjector>();
                services.AddSingleton(_outboxFaults);
            }

            if (_useBlockingCollectionRepository)
            {
                services.RemoveAll<ICollectionRepository>();
                services.AddSingleton<ICollectionRepository>(
                    BlockingRepository);
            }

            services.RemoveAll<IClock>();
            services.AddSingleton(_clock);

            services.RemoveAll<IEmailSender>();
            services.AddSingleton(_emailSender);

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
        DropDatabase();
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        DropDatabase();
        GC.SuppressFinalize(this);
    }

    private void DropDatabase()
    {
        if (_databaseDropped)
            return;
        _databaseDropped = true;

        using var connection = new SqlConnection(_serverConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            $"IF DB_ID(N'{_databaseName}') IS NOT NULL BEGIN " +
            $"ALTER DATABASE [{_databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; " +
            $"DROP DATABASE [{_databaseName}]; END";
        command.ExecuteNonQuery();
    }
}