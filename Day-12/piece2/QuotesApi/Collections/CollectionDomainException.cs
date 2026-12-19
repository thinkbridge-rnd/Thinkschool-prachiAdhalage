namespace QuotesApi.Collections;

/// <summary>
/// Thrown when a Collection aggregate invariant is violated
/// (invalid name, invalid owner/quote id, more than 50 items, duplicate quote).
/// Mapped to 400 ProblemDetails by the endpoints.
/// </summary>
public sealed class CollectionDomainException(string message) : Exception(message);
