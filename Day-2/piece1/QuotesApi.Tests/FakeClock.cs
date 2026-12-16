using QuotesApi.Common;

namespace QuotesApi.Tests;

/// <summary>
/// Test-only clock whose time is set by the test. Registered in place of
/// SystemClock through TestWebApplicationFactory.
/// </summary>
public sealed class FakeClock : IClock
{
    public DateTimeOffset UtcNow { get; set; }
}
