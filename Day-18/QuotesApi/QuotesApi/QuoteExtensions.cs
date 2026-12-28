
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using QuotesApi.Data;
using QuotesApi.Models;
using QuotesApi.Common;
using QuotesApi.Collections;
using QuotesApi.Diagnostics;
using QuotesApi.Validation;
using QuotesApi.Authors;
using QuotesApi.Notifications;

namespace QuotesApi;

public static class QuoteExtensions
{
    // Configure the database provider and Dependency Injection.
    // Database:Provider picks the engine (default Sqlite):
    //   Sqlite    -> ConnectionStrings:QuotesDb (the local quotes.db file)
    //   SqlServer -> ConnectionStrings:QuotesDbSqlServer (Day 11 profiling);
    //                supply it via user secrets or an environment variable,
    //                never in appsettings. Locally it holds the Docker SA
    //                password; in Azure (Day 17) it holds no secret at all:
    //                "Authentication=Active Directory Managed Identity" makes
    //                SqlClient get a token for the Container App's identity.
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var provider = GetDatabaseProvider(configuration);

        if (provider == DatabaseProvider.SqlServer)
        {
            var connectionString =
                configuration.GetConnectionString("QuotesDbSqlServer");

            if (string.IsNullOrWhiteSpace(connectionString))
                throw new InvalidOperationException(
                    "Database:Provider is SqlServer but ConnectionStrings:QuotesDbSqlServer is not set.");

            services.AddDbContext<QuotesDbContext>(options =>
                options.UseQuotesSqlServer(connectionString));
        }
        else
        {
            var connectionString =
                configuration.GetConnectionString("QuotesDb");

            services.AddDbContext<QuotesDbContext>(options =>
                options.UseSqlite(connectionString));
        }

        // Scoped (AddDbContext default): a DbContext tracks changes and is not
        // thread-safe, so each request gets its own instance, disposed at the end.
        // Scoped: repositories depend on the scoped DbContext, so they must live
        // per request too; a singleton would hold one DbContext across requests.
        services.AddScoped<IQuoteRepository, QuoteRepository>();
        services.AddScoped<ICollectionRepository, CollectionRepository>();

        // Day 12 Dapper: GET /api/authors/quotes reads through the Dapper reader.
        // Scoped: both readers use the scoped DbContext (Dapper runs on its
        // DbConnection), so they must live per request like the repositories.
        // The EF reader is always registered by its concrete type, for
        // comparison (tests and benchmarks).
        // Authors:Reader = Ef switches the endpoint back to EF, so the same
        // k6 load test can measure both readers end to end (default: Dapper).
        if (string.Equals(configuration["Authors:Reader"], "Ef", StringComparison.OrdinalIgnoreCase))
            services.AddScoped<IAuthorQuotesReader, EfAuthorQuotesReader>();
        else
            services.AddScoped<IAuthorQuotesReader, DapperAuthorQuotesReader>();
        services.AddScoped<EfAuthorQuotesReader>();

        // Singleton: SystemClock has no state and is thread-safe, so one shared
        // instance for the app's lifetime is enough.
        services.AddSingleton<IClock, SystemClock>();

        // Transient: the validator is a cheap, stateless object with nothing to
        // share or dispose, so a new instance per resolution is safe and costs nothing.
        services.AddTransient<IQuoteRequestValidator, QuoteRequestValidator>();

        // Day 12 CQRS-lite: MediatR finds every IRequestHandler in this assembly.
        // Transient (MediatR default): handlers hold no state of their own; they
        // receive the scoped repositories/DbContext of the current request.
        services.AddMediatR(cfg =>
            cfg.RegisterServicesFromAssemblyContaining<Program>());

        return services;
    }

    public enum DatabaseProvider
    {
        Sqlite,
        SqlServer
    }

    public static DatabaseProvider GetDatabaseProvider(
        IConfiguration configuration)
    {
        var value = configuration["Database:Provider"];

        if (string.IsNullOrWhiteSpace(value))
            return DatabaseProvider.Sqlite;

        return Enum.TryParse<DatabaseProvider>(value, ignoreCase: true, out var provider)
            ? provider
            : throw new InvalidOperationException(
                $"Unknown Database:Provider '{value}'. Use Sqlite or SqlServer.");
    }

    // Day 17: one place for the SQL Server options, used by the app and by the
    // integration tests. Retries transient errors: Azure SQL serverless pauses
    // when idle, and the first connection after a pause fails while it resumes.
    public static DbContextOptionsBuilder UseQuotesSqlServer(
        this DbContextOptionsBuilder options,
        string connectionString,
        string? migrationsAssembly = null) =>
        options.UseSqlServer(connectionString, sql =>
        {
            sql.EnableRetryOnFailure(
                maxRetryCount: 6,
                maxRetryDelay: TimeSpan.FromSeconds(10),
                errorNumbersToAdd: null);
            if (migrationsAssembly is not null)
                sql.MigrationsAssembly(migrationsAssembly);
        });

    public static async Task ApplyMigrationsAsync(
        this WebApplication app)
    {
        // The migrations in this project are SQLite migrations. The SQL Server
        // schema comes from the SQL Server migration set in QuotesApi.Tests,
        // applied with `dotnet ef database update`, so skip it here.
        if (GetDatabaseProvider(app.Configuration) == DatabaseProvider.SqlServer)
        {
            // Day 17: log how the app authenticates to SQL Server (the mode
            // only, e.g. ActiveDirectoryManagedIdentity), never the connection
            // string, a password or a token.
            var sqlBuilder = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(
                app.Configuration.GetConnectionString("QuotesDbSqlServer"));
            app.Logger.LogInformation(
                "Database:Provider is SqlServer; server {SqlServer}, database {SqlDatabase}, authentication {SqlAuthentication}, password set: {SqlPasswordSet}. Skipping startup migrations (schema is applied with dotnet ef).",
                sqlBuilder.DataSource,
                sqlBuilder.InitialCatalog,
                sqlBuilder.Authentication,
                !string.IsNullOrEmpty(sqlBuilder.Password));
            return;
        }

        await using var scope = app.Services.CreateAsyncScope();

        var dbContext = scope.ServiceProvider
            .GetRequiredService<QuotesDbContext>();

        await dbContext.Database.MigrateAsync();
    }

    // Register all Quote API endpoints
    public static IEndpointRouteBuilder MapQuoteEndpoints(
        this IEndpointRouteBuilder app)
    {
        // GET: Retrieve quotes with pagination
        app.MapGet("/api/quotes", async (
            int? page,
            int? size,
            IQuoteRepository repository,
            CancellationToken cancellationToken) =>
        {
            int currentPage = page ?? 1;
            int pageSize = size ?? 10;

            var errors = new Dictionary<string, string[]>();

            if (currentPage < 1)
                errors["page"] = ["Page must be at least 1."];

            if (pageSize < 1 || pageSize > 100)
                errors["size"] = ["Size must be between 1 and 100."];

            if (errors.Count > 0)
                return (IResult)Results.ValidationProblem(errors);

            var quotes = await repository.GetPageAsync(
                currentPage, pageSize, cancellationToken);

            return (IResult)Results.Ok(quotes);
        });

        // POST: Create a quote
        app.MapPost("/api/quotes", async (
            CreateQuoteRequest request,
            IQuoteRepository repository,
            IQuoteRequestValidator validator,
            IClock clock,
            HttpContext context,
            IOwnerEmailResolver ownerEmails,
            QuoteNotificationSignal notificationSignal,
            Microsoft.Extensions.Options.IOptions<QuotesApi.Configuration.EmailOptions> emailOptions,
            ILogger<QuoteNotificationSignal> logger,
            CancellationToken cancellationToken) =>
        {
            var ownerId = context.User.FindFirst(
                System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;

            if (string.IsNullOrEmpty(ownerId))
                return Results.Unauthorized();

            // Request shape first (every missing field reported at once),
            // then the domain rules in Quote.Create (lengths, trimming).
            var errors = validator.Validate(request);

            if (errors.Count > 0)
                return (IResult)Results.ValidationProblem(errors);

            var result = Quote.Create(
                request.Author,
                request.Text,
                ownerId,
                clock.UtcNow);

            if (!result.IsSuccess)
                return (IResult)Results.ValidationProblem(
                    new Dictionary<string, string[]>
                    {
                        [result.Error!.Field] = [result.Error.Message]
                    });

            // Day 18: queue an email to the quote's owner in the outbox, saved in
            // the same transaction as the quote. The email itself is sent later
            // by QuoteNotificationWorker, so a slow or failing email provider
            // never slows down or fails this request.
            QuoteNotification? notification = null;

            if (emailOptions.Value.Enabled)
            {
                var recipient = await ownerEmails.ResolveAsync(ownerId, cancellationToken);

                if (recipient is not null)
                    notification = QuoteNotification.ForNewQuote(result.Value!, recipient, clock.UtcNow);
                else
                    logger.LogInformation(
                        "No local email for quote owner {OwnerId}; no notification queued",
                        ownerId);
            }

            var createdQuote = await repository.AddAsync(
                result.Value!, notification, cancellationToken);

            // Wake the worker now instead of at its next poll. Never blocks.
            if (notification is not null)
                notificationSignal.Notify();

            return (IResult)Results.Created(
                $"/api/quotes/{createdQuote.Id}", createdQuote);

        }).RequireAuthorization("can-edit-quotes");

        // GET: Retrieve a quote by ID
        app.MapGet("/api/quotes/{id:int}", async (
            int id,
            IQuoteRepository repository,
            CancellationToken cancellationToken) =>
        {
            var quote = await repository.GetByIdAsync(
                id, cancellationToken);

            if (quote is null)
                return (IResult)Results.NotFound();

            return (IResult)Results.Ok(quote);
        });

        // DELETE: Soft-delete a quote by ID
        app.MapDelete("/api/quotes/{id:int}", async (
            int id,
            IQuoteRepository repository,
            IAuthorizationService authorizationService,
            HttpContext context,
            CancellationToken cancellationToken) =>
        {
            // Custom span: load, ownership check and soft delete as one
            // business operation, tagged with the quote id and the outcome.
            using var activity = QuotesTelemetry.ActivitySource.StartActivity(
                QuotesTelemetry.Spans.QuoteDelete);
            activity?.SetTag(QuotesTelemetry.Tags.QuoteId, id);

            try
            {
                var quote = await repository.GetByIdAsync(
                    id, cancellationToken);

                if (quote is null)
                {
                    activity?.SetTag(QuotesTelemetry.Tags.QuoteDeleteOutcome, "not_found");
                    return Results.NotFound();
                }

                var authorizationResult =
                    await authorizationService.AuthorizeAsync(
                        context.User,
                        quote,
                        "delete-own-quote");

                if (!authorizationResult.Succeeded)
                {
                    activity?.SetTag(QuotesTelemetry.Tags.QuoteDeleteOutcome, "forbidden");
                    return Results.Forbid();
                }

                var deleted = await repository.DeleteAsync(
                    id, cancellationToken);

                if (!deleted)
                {
                    activity?.SetTag(QuotesTelemetry.Tags.QuoteDeleteOutcome, "not_found");
                    return Results.NotFound();
                }

                activity?.SetTag(QuotesTelemetry.Tags.QuoteDeleteOutcome, "deleted");
                return Results.NoContent();
            }
            catch (Exception ex)
            {
                QuotesTelemetry.RecordFailure(activity, ex);
                throw;
            }

        }).RequireAuthorization();

        return app;
    }
}
