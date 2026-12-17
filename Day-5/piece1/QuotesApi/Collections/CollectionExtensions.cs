
using Microsoft.AspNetCore.Routing;
using QuotesApi.Common;
using QuotesApi.Diagnostics;

namespace QuotesApi.Collections;

public static class CollectionExtensions
{
    public static IEndpointRouteBuilder MapCollectionEndpoints(
        this IEndpointRouteBuilder app)
    {
        // POST: Create a collection
        app.MapPost("/api/collections", async (
            CreateCollectionRequest request,
            ICollectionRepository repository,
            CancellationToken cancellationToken) =>
        {
            try
            {
                var collection = new Collection(
                    request.Name,
                    request.OwnerId);

                await repository.AddAsync(
                    collection, cancellationToken);

                return Results.Created(
                    $"/api/collections/{collection.Id}",
                    collection);
            }
            catch (ArgumentException ex)
            {
                return Results.ValidationProblem(
                    new Dictionary<string, string[]>
                    {
                        ["collection"] = [ex.Message]
                    });
            }
        });

        // GET: Retrieve a collection
        app.MapGet("/api/collections/{id:int}", async (
            int id,
            ICollectionRepository repository,
            CancellationToken cancellationToken) =>
        {
            var collection = await repository.GetByIdAsync(
                id, cancellationToken);

            return collection is null
                ? Results.NotFound()
                : Results.Ok(collection);
        });

        // GET: The quotes in a collection, in the order they were added.
        // Deliberately slow (Day 5 trace diagnosis): after loading the
        // collection it loads each quote with its own query inside the loop,
        // so a collection with N items costs 1 + N database round trips (N+1).
        app.MapGet("/api/collections/{id:int}/quotes", async (
            int id,
            ICollectionRepository collectionRepository,
            IQuoteRepository quoteRepository,
            CancellationToken cancellationToken) =>
        {
            var collection = await collectionRepository.GetByIdAsync(
                id, cancellationToken);

            if (collection is null)
                return Results.NotFound();

            // Custom span around the quote loading, so the trace shows exactly
            // where the time goes: every per-item query nests under it.
            using var activity = QuotesTelemetry.ActivitySource.StartActivity(
                QuotesTelemetry.Spans.CollectionLoadQuotes);
            activity?.SetTag(
                QuotesTelemetry.Tags.CollectionItemCount, collection.Items.Count);

            var quotes = new List<QuotesApi.Models.Quote>();

            foreach (var item in collection.Items.OrderBy(item => item.AddedAt))
            {
                // One query per item: this is the N+1.
                var quote = await quoteRepository.GetByIdAsync(
                    item.QuoteId, cancellationToken);

                if (quote is not null)
                    quotes.Add(quote);
            }

            return Results.Ok(quotes);
        });

        // POST: Add a quote to a collection
        app.MapPost("/api/collections/{id:int}/items", async (
    int id,
    AddQuoteRequest request,
    ICollectionRepository collectionRepository,
    IQuoteRepository quoteRepository,
    IClock clock,
    CancellationToken cancellationToken) => 
        {
            var collection = await collectionRepository.GetByIdAsync(
                id, cancellationToken);

            if (collection is null)
                return Results.NotFound();

            var quote = await quoteRepository.GetByIdAsync(
                request.QuoteId, cancellationToken);

            if (quote is null)
                return Results.NotFound(
                    new { message = "Quote not found." });

            try
            {collection.AddItem(request.QuoteId, clock.UtcNow);
                

                await collectionRepository.UpdateAsync(
                    collection, cancellationToken);

                return Results.NoContent();
            }
            catch (ArgumentException ex)
            {
                return Results.ValidationProblem(
                    new Dictionary<string, string[]>
                    {
                        ["quoteId"] = [ex.Message]
                    });
            }
            catch (InvalidOperationException ex)
            {
                return Results.Conflict(
                    new { message = ex.Message });
            }
        });

        // DELETE: Remove a quote from a collection
        app.MapDelete(
            "/api/collections/{id:int}/items/{quoteId:int}",
            async (
                int id,
                int quoteId,
                ICollectionRepository repository,
                CancellationToken cancellationToken) =>
        {
            var collection = await repository.GetByIdAsync(
                id, cancellationToken);

            if (collection is null)
                return Results.NotFound();

            try
            {
                collection.RemoveItem(quoteId);

                await repository.UpdateAsync(
                    collection, cancellationToken);

                return Results.NoContent();
            }
            catch (InvalidOperationException ex)
            {
                return Results.NotFound(
                    new { message = ex.Message });
            }
        });

        // DELETE: Delete a collection
        app.MapDelete("/api/collections/{id:int}", async (
            int id,
            ICollectionRepository repository,
            CancellationToken cancellationToken) =>
        {
            var collection = await repository.GetByIdAsync(
                id, cancellationToken);

            if (collection is null)
                return Results.NotFound();

            await repository.DeleteAsync(
                collection, cancellationToken);

            return Results.NoContent();
        });

        return app;
    }
}
