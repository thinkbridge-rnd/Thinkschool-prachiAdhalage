namespace BuildingBlocks.Abstractions;

/// <summary>Thrown when a business rule is broken.</summary>
public class DomainException(string message) : Exception(message);
