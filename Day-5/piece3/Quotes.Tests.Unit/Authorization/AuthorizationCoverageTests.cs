using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using QuotesApi.Authorization;
using QuotesApi.Models;

namespace Quotes.Tests.Unit.Authorization;

public class AuthorizationCoverageTests
{
    [Fact]
    public async Task DeleteOwnQuote_WithAuthenticatedPrincipalMissingNameIdentifier_DoesNotSucceed()
    {
        var requirement = new DeleteOwnQuoteRequirement();
        var principal = new ClaimsPrincipal(
            new ClaimsIdentity(
                Array.Empty<Claim>(),
                authenticationType: "Test"));
        var quote = Quote.Create(
            "Test Author",
            "Test quote",
            "owner-id").Value!;
        var context = new AuthorizationHandlerContext(
            new[] { requirement },
            principal,
            quote);
        var handler = new DeleteOwnQuoteHandler();

        await handler.HandleAsync(context);

        context.HasSucceeded.Should().BeFalse();
    }
}
