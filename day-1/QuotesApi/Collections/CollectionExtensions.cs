
using Microsoft.AspNetCore.Routing;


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
                    CollectionResponse.From(collection));
            }
            catch (CollectionDomainException ex)
            {
                return InvariantViolated(ex);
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
                ? CollectionNotFound(id)
                : Results.Ok(CollectionResponse.From(collection));
        });

        // POST: Add a quote to a collection
        app.MapPost("/api/collections/{id:int}/items", async (
            int id,
            AddQuoteRequest request,
            ICollectionRepository collectionRepository,
            IQuoteRepository quoteRepository,
            CancellationToken cancellationToken) =>
        {
            var collection = await collectionRepository.GetByIdAsync(
                id, cancellationToken);

            if (collection is null)
                return CollectionNotFound(id);

            var quote = await quoteRepository.GetByIdAsync(
                request.QuoteId, cancellationToken);

            if (quote is null)
                return Results.Problem(
                    statusCode: StatusCodes.Status404NotFound,
                    title: "Quote not found.",
                    detail: $"Quote {request.QuoteId} does not exist.");

            try
            {
                // All mutation goes through the aggregate root.
                collection.AddItem(request.QuoteId);

                await collectionRepository.UpdateAsync(
                    collection, cancellationToken);

                return Results.NoContent();
            }
            catch (CollectionDomainException ex)
            {
                return InvariantViolated(ex);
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
                return CollectionNotFound(id);

            try
            {
                collection.RemoveItem(quoteId);

                await repository.UpdateAsync(
                    collection, cancellationToken);

                return Results.NoContent();
            }
            catch (CollectionItemNotFoundException ex)
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status404NotFound,
                    title: "Quote not in collection.",
                    detail: ex.Message);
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
                return CollectionNotFound(id);

            await repository.DeleteAsync(
                collection, cancellationToken);

            return Results.NoContent();
        });

        return app;
    }

    // Domain invariant violation -> 400 ProblemDetails
    private static IResult InvariantViolated(CollectionDomainException ex) =>
        Results.Problem(
            statusCode: StatusCodes.Status400BadRequest,
            title: "Collection rule violated.",
            detail: ex.Message);

    private static IResult CollectionNotFound(int id) =>
        Results.Problem(
            statusCode: StatusCodes.Status404NotFound,
            title: "Collection not found.",
            detail: $"Collection {id} does not exist.");
}
