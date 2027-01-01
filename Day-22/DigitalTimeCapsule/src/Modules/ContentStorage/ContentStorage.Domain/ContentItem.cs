namespace ContentStorage.Domain;

public enum ContentKind
{
    Message,
    Photo,
    File
}

/// <summary>
/// One piece of capsule content. The bytes live in storage (encrypted);
/// this entity only records what the item is and where it is stored.
/// CapsuleManagement refers to it by Id (ContentReference).
/// </summary>
public sealed class ContentItem(Guid id, Guid capsuleId, ContentKind kind, string storageKey)
{
    public Guid Id { get; } = id;
    public Guid CapsuleId { get; } = capsuleId;
    public ContentKind Kind { get; } = kind;
    public string StorageKey { get; } = storageKey;
}
