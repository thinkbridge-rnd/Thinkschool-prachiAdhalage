using Dapper;
using Microsoft.EntityFrameworkCore;
using QuotesApi.Data;

namespace QuotesApi.Authors;

/// <summary>
/// Dapper version of the same query (Day 12). Same shape as the EF SQL: one
/// round trip, the author page as an IN (...) subquery, only three columns.
///
/// What EF did for us that this class must do by hand:
///   - IsDeleted = 0: Dapper knows nothing about EF's global query filter.
///   - Paging syntax: SQL is provider-specific (OFFSET/FETCH vs LIMIT/OFFSET).
///   - Parameters: values only ever go in as @Skip / @Take, never concatenated.
///
/// It runs on EF's own DbConnection, so there is one connection string and
/// one pool; Dapper opens the connection if it is closed and closes it again.
/// </summary>
public sealed class DapperAuthorQuotesReader : IAuthorQuotesReader
{
    // SQL Server: ORDER BY + OFFSET/FETCH is allowed inside the IN subquery.
    // Both parts are served by IX_Quotes_IsDeleted_Author (IsDeleted, Author) INCLUDE (Text).
    internal const string SqlServerSql = """
        SELECT q.Author, q.Id, q.Text
        FROM Quotes AS q
        WHERE q.IsDeleted = 0
          AND q.Author IN (
              SELECT DISTINCT a.Author
              FROM Quotes AS a
              WHERE a.IsDeleted = 0
              ORDER BY a.Author
              OFFSET @Skip ROWS FETCH NEXT @Take ROWS ONLY)
        ORDER BY q.Author, q.Id;
        """;

    // SQLite (the default local provider): same query, LIMIT/OFFSET paging.
    internal const string SqliteSql = """
        SELECT q.Author, q.Id, q.Text
        FROM Quotes AS q
        WHERE q.IsDeleted = 0
          AND q.Author IN (
              SELECT DISTINCT a.Author
              FROM Quotes AS a
              WHERE a.IsDeleted = 0
              ORDER BY a.Author
              LIMIT @Take OFFSET @Skip)
        ORDER BY q.Author, q.Id;
        """;

    private readonly QuotesDbContext _db;

    public DapperAuthorQuotesReader(QuotesDbContext db)
    {
        _db = db;
    }

    public async Task<IReadOnlyList<AuthorWithQuotes>> GetPageAsync(
        int page,
        int size,
        CancellationToken cancellationToken)
    {
        var sql = _db.Database.IsSqlServer() ? SqlServerSql : SqliteSql;
        var connection = _db.Database.GetDbConnection();

        var command = new CommandDefinition(
            sql,
            new { Skip = (page - 1) * size, Take = size },
            cancellationToken: cancellationToken);

        // Dapper maps each row straight onto AuthorQuoteRow by column name
        // (Author, Id, Text): no change tracking, no LINQ translation.
        var rows = await connection.QueryAsync<AuthorQuoteRow>(command);

        return AuthorQuotesGrouping.Group(rows);
    }
}
