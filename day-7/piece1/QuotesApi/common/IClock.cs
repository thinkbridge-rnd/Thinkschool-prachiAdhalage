namespace QuotesApi.Common;

public interface IClock
{
    DateTimeOffset UtcNow { get; }
}