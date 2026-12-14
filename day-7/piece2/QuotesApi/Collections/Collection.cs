
namespace QuotesApi.Collections;

public sealed class Collection
{
    private readonly List<CollectionItem> _items = [];

    public int Id { get; private set; }
    public string Name { get; private set; }
    public int OwnerId { get; private set; }

    public IReadOnlyCollection<CollectionItem> Items => _items.AsReadOnly();

    public Collection(string name, int ownerId)
    {
        ValidateName(name);

        if (ownerId <= 0)
            throw new ArgumentException("OwnerId must be positive.");

        Name = name;
        OwnerId = ownerId;
    }

    public void Rename(string name)
    {
        ValidateName(name);
        Name = name;
    }

    public void AddItem(int quoteId, DateTimeOffset addedAt)
    {
        if (quoteId <= 0)
            throw new ArgumentException("QuoteId must be positive.");

        if (_items.Count >= 50)
            throw new InvalidOperationException(
                "A collection cannot contain more than 50 items.");

        if (_items.Any(item => item.QuoteId == quoteId))
            throw new InvalidOperationException(
                "This quote already exists in the collection.");

        _items.Add(new CollectionItem(quoteId, addedAt));
    }

    public void RemoveItem(int quoteId)
    {
        var item = _items.FirstOrDefault(item => item.QuoteId == quoteId);

        if (item is null)
            throw new InvalidOperationException(
                "Quote does not exist in this collection.");

        _items.Remove(item);
    }

    private static void ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) ||
            name.Length < 3 ||
            name.Length > 80)
        {
            throw new ArgumentException(
                "Collection name must be between 3 and 80 characters.");
        }
    }
}
