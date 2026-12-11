using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using QuotesApi.Auth;
using QuotesApi.Data;
using QuotesApi.Models;

namespace Quotes.Tests.Unit.Auth;

public class AuthServiceTests
{
    [Fact]
    public async Task AuthenticateAsync_WithUnknownEmail_ReturnsNull()
    {
        await using var database = await TestDatabase.CreateAsync();
        var service = new AuthService(database.Context);

        var result = await service.AuthenticateAsync(
            "missing@example.com", "password", CancellationToken.None);

        result.Should().BeNull();
    }

    [Fact]
    public async Task AuthenticateAsync_WithIncorrectPassword_ReturnsNull()
    {
        await using var database = await TestDatabase.CreateAsync();
        var user = new User(
            "user@example.com",
            BCrypt.Net.BCrypt.HashPassword("correct-password"));
        database.Context.Users.Add(user);
        await database.Context.SaveChangesAsync();
        var service = new AuthService(database.Context);

        var result = await service.AuthenticateAsync(
            user.Email, "incorrect-password", CancellationToken.None);

        result.Should().BeNull();
    }

    [Fact]
    public async Task AuthenticateAsync_WithCorrectCredentials_ReturnsUser()
    {
        await using var database = await TestDatabase.CreateAsync();
        var user = new User(
            "user@example.com",
            BCrypt.Net.BCrypt.HashPassword("correct-password"));
        database.Context.Users.Add(user);
        await database.Context.SaveChangesAsync();
        var service = new AuthService(database.Context);

        var result = await service.AuthenticateAsync(
            user.Email, "correct-password", CancellationToken.None);

        result.Should().NotBeNull();
        result!.Id.Should().Be(user.Id);
        result.Email.Should().Be(user.Email);
    }

    private sealed class TestDatabase : IAsyncDisposable
    {
        private TestDatabase(
            SqliteConnection connection,
            QuotesDbContext context)
        {
            Connection = connection;
            Context = context;
        }

        public SqliteConnection Connection { get; }
        public QuotesDbContext Context { get; }

        public static async Task<TestDatabase> CreateAsync()
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var options = new DbContextOptionsBuilder<QuotesDbContext>()
                .UseSqlite(connection)
                .Options;
            var context = new QuotesDbContext(options);
            await context.Database.EnsureCreatedAsync();
            return new TestDatabase(connection, context);
        }

        public async ValueTask DisposeAsync()
        {
            await Context.DisposeAsync();
            await Connection.DisposeAsync();
        }
    }
}
