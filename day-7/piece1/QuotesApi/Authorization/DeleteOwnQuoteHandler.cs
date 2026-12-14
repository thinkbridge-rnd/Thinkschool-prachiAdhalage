using Microsoft.AspNetCore.Authorization;
using QuotesApi.Models;
using System.Security.Claims;

namespace QuotesApi.Authorization;

public class DeleteOwnQuoteHandler
    : AuthorizationHandler<DeleteOwnQuoteRequirement, Quote>
{
    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        DeleteOwnQuoteRequirement requirement,
        Quote quote)
    {
        var userId = context.User.FindFirst(
            ClaimTypes.NameIdentifier)?.Value;

        if (userId != null && userId == quote.OwnerId)
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}