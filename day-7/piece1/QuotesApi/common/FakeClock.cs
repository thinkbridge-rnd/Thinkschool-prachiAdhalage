namespace QuotesApi.Common;

public sealed class FakeClock : IClock
{
    public DateTimeOffset UtcNow { get; set; }
}