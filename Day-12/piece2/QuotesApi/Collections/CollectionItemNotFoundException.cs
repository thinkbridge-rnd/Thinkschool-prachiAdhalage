namespace QuotesApi.Collections;

/// <summary>
/// Thrown when trying to remove a quote that is not in the collection.
/// Mapped to 404 ProblemDetails by the endpoints.
/// </summary>
public sealed class CollectionItemNotFoundException(string message) : Exception(message);
