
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
        // Two database round trips regardless of collection size: one for the
        // collection and its items, one for all of its quotes (WHERE Id IN).
        // This replaced an N+1 loop that ran one query per item (Day 5).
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
            // where the time goes: the single batched query nests under it.
            using var activity = QuotesTelemetry.ActivitySource.StartActivity(
                QuotesTelemetry.Spans.CollectionLoadQuotes);
            activity?.SetTag(
                QuotesTelemetry.Tags.CollectionItemCount, collection.Items.Count);

            var orderedItems = collection.Items
                .OrderBy(item => item.AddedAt)
                .ToList();

            // One query for all quotes instead of one query per item.
            var quotesById = (await quoteRepository.GetByIdsAsync(
                    orderedItems.Select(item => item.QuoteId).ToList(),
                    cancellationToken))
                .ToDictionary(quote => quote.Id);

            // The IN query returns rows in no particular order, so restore the
            // order the items were added in; skip quotes that no longer exist.
            var quotes = orderedItems
                .Where(item => quotesById.ContainsKey(item.QuoteId))
                .Select(item => quotesById[item.QuoteId])
                .ToList();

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
