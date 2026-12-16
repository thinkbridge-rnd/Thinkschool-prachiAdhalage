
using Microsoft.AspNetCore.Routing;
using QuotesApi.Common;

namespace QuotesApi.Collections;

public static class CollectionExtensions
{
    // Authorization policy required by every endpoint that changes a collection.
    public const string EditCollectionsPolicy = "can-edit-collections";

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
        }).RequireAuthorization(EditCollectionsPolicy);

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
        }).RequireAuthorization(EditCollectionsPolicy);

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
        }).RequireAuthorization(EditCollectionsPolicy);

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
        }).RequireAuthorization(EditCollectionsPolicy);

        return app;
    }
}
