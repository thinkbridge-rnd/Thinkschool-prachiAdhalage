
using MediatR;
using Microsoft.AspNetCore.Routing;
using QuotesApi.Collections.Commands;
using QuotesApi.Collections.Queries;
using QuotesApi.Common;

namespace QuotesApi.Collections;

// Day 12 CQRS-lite: the endpoints only translate HTTP <-> MediatR.
//   Commands (write): handlers load the Collection aggregate through
//                     ICollectionRepository; the aggregate enforces the rules.
//   Query (read):     a handler projects straight from the DbContext into a
//                     screen-shaped read model; no aggregate, no tracking.
public static class CollectionExtensions
{
    // Authorization policy required by every endpoint that changes a collection.
    public const string EditCollectionsPolicy = "can-edit-collections";

    public static IEndpointRouteBuilder MapCollectionEndpoints(
        this IEndpointRouteBuilder app)
    {
        // POST: Create a collection (command), then return it (query).
        app.MapPost("/api/collections", async (
            CreateCollectionRequest request,
            ISender sender,
            CancellationToken cancellationToken) =>
        {
            var result = await sender.Send(
                new CreateCollectionCommand(request.Name, request.OwnerId),
                cancellationToken);

            if (!result.IsSuccess)
                return Problem(result.Status, result.Title, result.Detail);

            // The command only returns the id; the body comes from the read side.
            var created = await sender.Send(
                new GetCollectionDetailsQuery(result.Value),
                cancellationToken);

            return Results.Created(
                $"/api/collections/{result.Value}",
                created);
        }).RequireAuthorization(EditCollectionsPolicy);

        // GET: Retrieve a collection (query -> read model)
        app.MapGet("/api/collections/{id:int}", async (
            int id,
            ISender sender,
            CancellationToken cancellationToken) =>
        {
            var collection = await sender.Send(
                new GetCollectionDetailsQuery(id),
                cancellationToken);

            return collection is null
                ? Results.Problem(
                    statusCode: StatusCodes.Status404NotFound,
                    title: CollectionErrors.CollectionNotFoundTitle,
                    detail: $"Collection {id} does not exist.")
                : Results.Ok(collection);
        });

        // POST: Add a quote to a collection (command)
        app.MapPost("/api/collections/{id:int}/items", async (
            int id,
            AddQuoteRequest request,
            ISender sender,
            CancellationToken cancellationToken) =>
        {
            var result = await sender.Send(
                new AddQuoteToCollectionCommand(id, request.QuoteId),
                cancellationToken);

            return ToNoContent(result);
        }).RequireAuthorization(EditCollectionsPolicy);

        // DELETE: Remove a quote from a collection (command)
        app.MapDelete(
            "/api/collections/{id:int}/items/{quoteId:int}",
            async (
                int id,
                int quoteId,
                ISender sender,
                CancellationToken cancellationToken) =>
        {
            var result = await sender.Send(
                new RemoveQuoteFromCollectionCommand(id, quoteId),
                cancellationToken);

            return ToNoContent(result);
        }).RequireAuthorization(EditCollectionsPolicy);

        // DELETE: Delete a collection (command)
        app.MapDelete("/api/collections/{id:int}", async (
            int id,
            ISender sender,
            CancellationToken cancellationToken) =>
        {
            var result = await sender.Send(
                new DeleteCollectionCommand(id),
                cancellationToken);

            return ToNoContent(result);
        }).RequireAuthorization(EditCollectionsPolicy);

        return app;
    }

    // Ok -> 204, failures -> ProblemDetails.
    private static IResult ToNoContent(CommandResult result) =>
        result.IsSuccess
            ? Results.NoContent()
            : Problem(result.Status, result.Title, result.Detail);

    // NotFound -> 404, Invalid (domain rule violated) -> 400.
    private static IResult Problem(
        CommandStatus status,
        string? title,
        string? detail) =>
        Results.Problem(
            statusCode: status == CommandStatus.NotFound
                ? StatusCodes.Status404NotFound
                : StatusCodes.Status400BadRequest,
            title: title,
            detail: detail);
}
