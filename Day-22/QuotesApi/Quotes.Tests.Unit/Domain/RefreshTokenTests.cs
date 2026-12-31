using FluentAssertions;
using QuotesApi.Common;
using QuotesApi.Models;

namespace Quotes.Tests.Unit.Domain;

public class RefreshTokenTests
{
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

    [Fact]
    public void Revoke_WithFakeClock_RecordsRevocationTime()
    {
        var clock = new FakeClock { UtcNow = Expiry };
        var token = new RefreshToken(
            1, "token-hash", Expiry.AddDays(1).UtcDateTime, Guid.NewGuid());

        token.Revoke(clock.UtcNow);

        token.IsRevoked.Should().BeTrue();
        token.RevokedAt.Should().Be(Expiry.UtcDateTime);
        token.ReplacedByToken.Should().BeNull();
    }

    [Fact]
    public void Revoke_WithReplacementHash_RecordsReplacement()
    {
        var clock = new FakeClock { UtcNow = Expiry };
        var token = new RefreshToken(
            1, "token-hash", Expiry.AddDays(1).UtcDateTime, Guid.NewGuid());

        token.Revoke(clock.UtcNow, "replacement-hash");

        token.ReplacedByToken.Should().Be("replacement-hash");
        token.RevokedAt.Should().Be(Expiry.UtcDateTime);
    }
}
