using QuotesApi.Common;

namespace Quotes.Tests.Unit;

/// <summary>
/// Test-only IClock whose time is set by the test. Lives in the test project so
/// it can never be registered by the production app.
/// </summary>
public sealed class FakeClock : IClock
{
    public DateTimeOffset UtcNow { get; set; }
}
