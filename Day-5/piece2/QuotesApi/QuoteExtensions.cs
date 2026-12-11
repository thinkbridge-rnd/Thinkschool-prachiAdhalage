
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

namespace QuotesApi;

public static class QuoteExtensions
{
    // Configure SQLite and Dependency Injection
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString =
            configuration.GetConnectionString("QuotesDb");

        // Fail fast at startup; the message names the key but never the value.
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException(
                "Configuration error: 'ConnectionStrings:QuotesDb' is missing.");

        services.AddDbContext<QuotesDbContext>(options =>
            options.UseSqlite(connectionString));

        services.AddScoped<IQuoteRepository, QuoteRepository>();
        services.AddScoped<ICollectionRepository, CollectionRepository>();
        services.AddSingleton<IClock, SystemClock>();

        return services;
    }

    public static async Task ApplyMigrationsAsync(
        this WebApplication app)
    {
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
            HttpContext context,
            CancellationToken cancellationToken) =>
        {
            var ownerId = context.User.FindFirst(
                System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;

            if (string.IsNullOrEmpty(ownerId))
                return Results.Unauthorized();

            var result = Quote.Create(
                request.Author,
                request.Text,
                ownerId);

            if (!result.IsSuccess)
                return (IResult)Results.ValidationProblem(
                    new Dictionary<string, string[]>
                    {
                        [result.Error!.Field] = [result.Error.Message]
                    });

            var createdQuote = await repository.AddAsync(
                result.Value!, cancellationToken);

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
