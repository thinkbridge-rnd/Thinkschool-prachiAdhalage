using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using QuotesApi.Data;

namespace QuotesApi.Tests;

// Used only by `dotnet ef migrations add` to generate the SQL Server migration set
// owned by this test project. No connection is opened.
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<QuotesDbContext>
{
    public QuotesDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<QuotesDbContext>()
            .UseSqlServer(
                "Server=localhost;Database=design_time_only;Integrated Security=true;TrustServerCertificate=true",
                o => o.MigrationsAssembly(typeof(DesignTimeDbContextFactory).Assembly.GetName().Name))
            .Options;

        return new QuotesDbContext(options);
    }
}
