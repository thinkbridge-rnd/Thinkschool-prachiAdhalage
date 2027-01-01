using BuildingBlocks.Abstractions;

namespace CapsuleManagement.Domain;

public readonly record struct CapsuleId(Guid Value)
{
    public static CapsuleId New() => new(Guid.NewGuid());
}

/// <summary>The user who owns a capsule. Every capsule must have one.</summary>
public readonly record struct OwnerId
{
    public OwnerId(Guid value)
    {
        if (value == Guid.Empty)
            throw new DomainException("A capsule must have an owner.");
        Value = value;
    }

    public Guid Value { get; }
}

public sealed record CapsuleTitle
{
    public const int MaxLength = 200;

    public CapsuleTitle(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new DomainException("A capsule title is required.");
        if (value.Trim().Length > MaxLength)
            throw new DomainException($"A capsule title must be at most {MaxLength} characters.");
        Value = value.Trim();
    }

    public string Value { get; }
}

public sealed record EmailAddress
{
    public EmailAddress(string value)
    {
        // Basic shape check only; full validation happens at the API boundary.
        if (string.IsNullOrWhiteSpace(value) || !value.Contains('@'))
            throw new DomainException("A valid email address is required.");
        Value = value.Trim().ToLowerInvariant();
    }

    public string Value { get; }
}

/// <summary>Someone who is emailed when the capsule unlocks.</summary>
public sealed record Recipient(EmailAddress Email);

/// <summary>
/// Points to an item (message, photo, file) owned by the ContentStorage module.
/// The capsule only holds the id; it never holds the content itself.
/// </summary>
public readonly record struct ContentReference(Guid ContentId);

public enum CapsuleStatus
{
    Draft,
    Scheduled,
    Unlocked
}
