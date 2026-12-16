using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using QuotesApi.Collections;
using QuotesApi.Common;
using QuotesApi.Data;

namespace QuotesApi.Tests;

public class TestWebApplicationFactory
    : WebApplicationFactory<Program>
{
    private readonly bool _useBlockingRepository;
    private readonly IClock? _clock;

    // Each factory gets its own SQLite file, so tests never touch quotes.db.
    private readonly string _connectionString =
        $"Data Source={Path.Combine(Path.GetTempPath(), $"quotes-tests-{Guid.NewGuid():N}.db")}";

    private bool _databaseDeleted;

    /// <param name="useBlockingRepository">
    /// Replace ICollectionRepository with a repository that blocks until cancelled.
    /// </param>
    /// <param name="clock">
    /// Replace the singleton IClock (SystemClock) with this instance, e.g. a FakeClock.
    /// </param>
    public TestWebApplicationFactory(
        bool useBlockingRepository = false,
        IClock? clock = null)
    {
        _useBlockingRepository = useBlockingRepository;
        _clock = clock;
    }

    public BlockingCollectionRepository BlockingRepository { get; } =
        new();

    protected override void ConfigureWebHost(
        IWebHostBuilder builder)
    {
        builder.ConfigureTestServices(services =>
        {
            // Swap the app's SQLite database for this factory's own file.
            // The app's startup migrations create the schema in it.
            services.RemoveAll<DbContextOptions<QuotesDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<QuotesDbContext>>();
            services.AddDbContext<QuotesDbContext>(options =>
                options.UseSqlite(_connectionString));

            if (_clock is not null)
            {
                services.RemoveAll<IClock>();
                services.AddSingleton(_clock);
            }

            if (_useBlockingRepository)
            {
                services.RemoveAll<ICollectionRepository>();
                services.AddSingleton<ICollectionRepository>(
                    BlockingRepository);
            }
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        DeleteDatabase();
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        DeleteDatabase();
        GC.SuppressFinalize(this);
    }

    private void DeleteDatabase()
    {
        if (_databaseDeleted)
            return;
        _databaseDeleted = true;

        using var connection = new SqliteConnection(_connectionString);
        SqliteConnection.ClearPool(connection);

        var path = new SqliteConnectionStringBuilder(_connectionString).DataSource;
        if (File.Exists(path))
            File.Delete(path);
    }
}
