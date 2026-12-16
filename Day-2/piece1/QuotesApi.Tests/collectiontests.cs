using QuotesApi.Collections;

namespace QuotesApi.Tests;

public class CollectionTests
{
    // Domain test: the aggregate stores whatever time it is given. The clock
    // itself is tested through DI in CollectionClockTests.
    [Fact]
    public void AddItem_StoresTheGivenTimestamp()
    {
        var addedAt = new DateTimeOffset(
            2026, 12, 8, 10, 0, 0, TimeSpan.Zero);

        var collection = new Collection("Test Collection", 1);

        collection.AddItem(1, addedAt);

        var item = collection.Items.First();

        Assert.Equal(addedAt, item.AddedAt);
    }
}
