# Day 3 – xUnit with Fluent Assertions

## Overview

The `Quotes.Tests.Unit` project contains focused tests for the quote factory, collection domain behavior, refresh-token expiry, and authentication services. The tests use xUnit for test discovery and execution, FluentAssertions for readable assertions, and deterministic test data to make the results reliable.

## Sample Test 1 – Quote Factory

`Create_WithValidInput_ReturnsTrimmedQuote` verifies that `Quote.Create` succeeds, trims the author and quote text, and retains the supplied owner ID.

```csharp
[Fact]
public void Create_WithValidInput_ReturnsTrimmedQuote()
{
    var result = Quote.Create("  Seneca  ", "  Luck is preparation.  ", OwnerId);

    result.IsSuccess.Should().BeTrue();
    result.Value.Should().NotBeNull();
    result.Value!.Author.Should().Be("Seneca");
    result.Value.Text.Should().Be("Luck is preparation.");
    result.Value.OwnerId.Should().Be(OwnerId);
    result.Value.IsDeleted.Should().BeFalse();
}
```

- **Arrange:** Provide author, quote text, and owner ID with surrounding spaces.
- **Act:** Call `Quote.Create`.
- **Assert:** FluentAssertions checks success, trimmed values, owner ID, and the initial deletion state.

## Sample Test 2 – Collection Validation

`AddItem_WithDuplicateQuoteId_ThrowsInvalidOperationException` verifies that adding a quote already present in the collection is rejected.

```csharp
[Fact]
public void AddItem_WithDuplicateQuoteId_ThrowsInvalidOperationException()
{
    var collection = new Collection("Valid name", 1);
    collection.AddItem(1, DateTimeOffset.UnixEpoch);

    var act = () => collection.AddItem(1, DateTimeOffset.UnixEpoch.AddDays(1));

    act.Should().Throw<InvalidOperationException>();
}
```

- **Arrange:** Create a collection and add quote ID `1`.
- **Act:** Attempt to add the same quote ID again.
- **Assert:** FluentAssertions verifies that `InvalidOperationException` is thrown.

## Sample Test 3 – Refresh Token Expiry

`IsExpiredAt_WithFakeClockAroundExpiry_ReturnsExpectedResult` checks expiry immediately before, exactly at, and immediately after the expiry instant. The test uses the existing `Expiry` constant in `RefreshTokenTests`.

```csharp
private static readonly DateTimeOffset Expiry =
    new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

[Theory]
[InlineData(-1, false)]
[InlineData(0, true)]
[InlineData(1, true)]
public void IsExpiredAt_WithFakeClockAroundExpiry_ReturnsExpectedResult(
    int secondsFromExpiry,
    bool expected)
{
    var clock = new FakeClock
    {
        UtcNow = Expiry.AddSeconds(secondsFromExpiry)
    };
    var token = new RefreshToken(
        1, "token-hash", Expiry.UtcDateTime, Guid.NewGuid());

    var isExpired = token.IsExpiredAt(clock.UtcNow);

    isExpired.Should().Be(expected);
}
```

- **Arrange:** Set `FakeClock` to one second before, at, or one second after expiry and create a token with the fixed expiry.
- **Act:** Evaluate `IsExpiredAt` using the fake clock’s time.
- **Assert:** FluentAssertions compares the result with the expected theory value. At the exact expiry instant, the token is expired.

## Test Execution Results

**Recorded test results from the prior test runs; no new tests were run to create this document.**

| Test suite | Total | Passed | Failed | Skipped | Duration |
|---|---:|---:|---:|---:|---:|
| Unit tests | 60 | 60 | 0 | 0 | 6.7 seconds |
| Integration tests | 26 | 26 | 0 | 0 | 12.5 seconds |
| **Combined** | **86** | **86** | **0** | **0** | — |

**Build status:** Successful.

## Testing Practices Followed

- **xUnit** is used for facts and theories.
- **FluentAssertions** provides expressive assertions.
- **NSubstitute** is used at a real dependency boundary in service tests.
- Tests follow **Arrange, Act, Assert (AAA)**.
- **`[Theory]` and `[InlineData]`** cover related inputs, including boundary values.
- **`FakeClock`** provides deterministic time for expiry and clock-dependent behavior.
- No `[SetUp]` methods are used; dependencies are arranged within each test.

## Conclusion

The assignment tests cover domain creation and validation, authentication services, refresh-token rotation and reuse detection, and fake-clock time behavior. The recorded runs show 86 passing unit and integration test cases, with no failures or skips.
