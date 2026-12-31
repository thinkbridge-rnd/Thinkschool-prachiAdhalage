using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using QuotesApi.Configuration;

namespace QuotesApi.Authorization;

/// <summary>
/// Day 17: requires that the call to the API carries a Managed Identity token.
///
/// Runs before UseAuthentication. When ManagedIdentityCaller:Required is on:
/// 1. The Authorization header must hold an Entra access token for this API
///    (scheme <see cref="ManagedIdentityCallerOptions.SchemeName"/>: issuer,
///    audience, signature and lifetime validated) issued to an application
///    (idtyp=app), whose client id is allowed, holding the required app role.
///    Missing or invalid token: 401. Valid token from another caller or without
///    the role: 403.
/// 2. The end user's own token, forwarded by the caller in UserTokenHeader, is
///    then moved into Authorization, so DynamicBearer, the user policies
///    (can-edit-quotes, delete-own-quote) and the endpoints run exactly as
///    before. The Managed Identity token never becomes the user: its role does
///    not grant quotes.write, and without a user token the request is anonymous.
///
/// The caller check uses its own scheme, not EntraJwt: handlers cache their
/// result per request, so sharing EntraJwt would hand the gateway's principal
/// to an Entra *user* token later in the same request.
///
/// Tokens are never logged; only the caller's client id and the reason a
/// request was rejected.
/// </summary>
public sealed class ManagedIdentityCallerMiddleware(
    RequestDelegate next,
    IOptions<ManagedIdentityCallerOptions> options,
    ILogger<ManagedIdentityCallerMiddleware> logger)
{
    private static int _acceptedLogged;

    /// <summary>
    /// True for an app-only (Managed Identity / client credentials) token.
    /// idtyp=app is decisive when present, but Entra emits idtyp only as an
    /// optional claim; the real Managed Identity token seen in Azure had none.
    /// Without it, an app-only token is one with no delegated scopes (scp) whose
    /// subject is the calling service principal itself (oid == sub), as
    /// Microsoft documents for telling app tokens from user tokens.
    /// </summary>
    private static bool IsAppOnlyToken(ClaimsPrincipal caller, string? tokenType)
    {
        if (tokenType is not null)
            return string.Equals(tokenType, "app", StringComparison.Ordinal);

        var objectId = caller.FindFirstValue("oid");
        return !caller.HasClaim(c => c.Type == "scp")
            && objectId is not null
            && string.Equals(objectId, caller.FindFirstValue("sub"), StringComparison.OrdinalIgnoreCase);
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var settings = options.Value;

        if (!settings.Required
            || HttpMethods.IsOptions(context.Request.Method)
            || context.Request.Path.StartsWithSegments("/health"))
        {
            await next(context);
            return;
        }

        var result = await context.AuthenticateAsync(ManagedIdentityCallerOptions.SchemeName);
        if (!result.Succeeded || result.Principal is null)
        {
            logger.LogWarning(
                "Rejected {Method} {Path}: no valid Managed Identity token ({Reason}).",
                context.Request.Method,
                context.Request.Path.Value,
                result.Failure?.GetType().Name ?? "no bearer token");
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            context.Response.Headers.WWWAuthenticate = "Bearer";
            return;
        }

        var caller = result.Principal;
        var tokenType = caller.FindFirstValue("idtyp");
        var clientId = caller.FindFirstValue("azp") ?? caller.FindFirstValue("appid");
        var roles = caller.FindAll("roles").Concat(caller.FindAll(ClaimTypes.Role)).Select(c => c.Value);

        var allowed = IsAppOnlyToken(caller, tokenType)
            && clientId is not null
            && settings.AllowedClientAppIds.Contains(clientId, StringComparer.OrdinalIgnoreCase)
            && roles.Contains(settings.RequiredRole, StringComparer.Ordinal);

        if (!allowed)
        {
            logger.LogWarning(
                "Rejected {Method} {Path}: caller {ClientId} (idtyp {TokenType}) is not an allowed Managed Identity with role {Role}.",
                context.Request.Method,
                context.Request.Path.Value,
                clientId ?? "(none)",
                tokenType ?? "(none)",
                settings.RequiredRole);
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        if (Interlocked.Exchange(ref _acceptedLogged, 1) == 0)
        {
            logger.LogInformation(
                "Managed Identity caller accepted: client id {ClientId}, object id {ObjectId}, tenant {TenantId}, idtyp {TokenType}, role {Role}.",
                clientId,
                caller.FindFirstValue("oid") ?? caller.FindFirstValue("http://schemas.microsoft.com/identity/claims/objectidentifier"),
                caller.FindFirstValue("tid") ?? caller.FindFirstValue("http://schemas.microsoft.com/identity/claims/tenantid"),
                tokenType,
                settings.RequiredRole);
        }

        context.Items[ManagedIdentityCallerOptions.SchemeName] = clientId;

        var userToken = context.Request.Headers[settings.UserTokenHeader].ToString();
        context.Request.Headers.Remove(settings.UserTokenHeader);
        if (string.IsNullOrWhiteSpace(userToken))
            context.Request.Headers.Remove(HeaderNames.Authorization);
        else
            context.Request.Headers.Authorization = userToken;

        await next(context);
    }
}
