
namespace QuotesApi.Collections;

public sealed class Collection
{
    public const int MaxItems = 50;
    public const int MinNameLength = 3;
    public const int MaxNameLength = 80;

    private readonly List<CollectionItem> _items = [];

    public int Id { get; private set; }
    public string Name { get; private set; }
    public int OwnerId { get; private set; }

    public IReadOnlyCollection<CollectionItem> Items => _items.AsReadOnly();

    public Collection(string name, int ownerId)
    {
        var validName = ValidateName(name);

        if (ownerId <= 0)
            throw new CollectionDomainException("OwnerId must be positive.");

        Name = validName;
        OwnerId = ownerId;
    }

    public void Rename(string name)
    {
        Name = ValidateName(name);
    }

    public void AddItem(int quoteId, DateTimeOffset addedAt)
    {
        if (quoteId <= 0)
            throw new CollectionDomainException("QuoteId must be positive.");

        if (_items.Count >= MaxItems)
            throw new CollectionDomainException(
                $"A collection cannot contain more than {MaxItems} items.");

        if (_items.Any(item => item.QuoteId == quoteId))
            throw new CollectionDomainException(
                "This quote already exists in the collection.");

        _items.Add(new CollectionItem(quoteId, addedAt));
    }

    public void RemoveItem(int quoteId)
    {
        var item = _items.FirstOrDefault(item => item.QuoteId == quoteId);

        if (item is null)
            throw new CollectionItemNotFoundException(
                $"Quote {quoteId} does not exist in this collection.");

        _items.Remove(item);
    }

    private static string ValidateName(string? name)
    {
        var trimmed = name?.Trim();

        if (string.IsNullOrEmpty(trimmed) ||
            trimmed.Length < MinNameLength ||
            trimmed.Length > MaxNameLength)
        {
            throw new CollectionDomainException(
                $"Collection name must be between {MinNameLength} and {MaxNameLength} characters.");
        }

        return trimmed;
    }
}
