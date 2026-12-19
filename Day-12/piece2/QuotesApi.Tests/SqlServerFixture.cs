using Testcontainers.MsSql;

namespace QuotesApi.Tests;

// One SQL Server 2022 container shared by every integration test class.
public sealed class SqlServerFixture : IAsyncLifetime
{
    public const string CollectionName = "SqlServer";

    private readonly MsSqlContainer _container =
        new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest").Build();

    // Set once the container is ready; read by TestWebApplicationFactory.
    public static string? SharedConnectionString { get; private set; }

    public string ConnectionString => _container.GetConnectionString();

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        SharedConnectionString = ConnectionString;
    }

    public async Task DisposeAsync()
    {
        SharedConnectionString = null;
        await _container.DisposeAsync();
    }
}

[CollectionDefinition(SqlServerFixture.CollectionName)]
public sealed class SqlServerCollection : ICollectionFixture<SqlServerFixture>
{
}
