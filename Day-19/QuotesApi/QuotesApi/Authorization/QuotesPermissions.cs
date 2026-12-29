using System.Security.Claims;

namespace QuotesApi.Authorization;

/// <summary>
/// Permission checks that work for both token sources behind DynamicBearer.
/// Internal JWTs carry "scope"; Entra delegated tokens carry "scp" (which the
/// JWT handler maps to <see cref="EntraScopeClaimType"/> by default); Entra
/// app-only tokens carry "roles" (mapped to <see cref="ClaimTypes.Role"/>).
/// </summary>
public static class QuotesPermissions
{
    public const string QuotesWrite = "quotes.write";

    public const string EntraScopeClaimType =
        "http://schemas.microsoft.com/identity/claims/scope";

    private static readonly HashSet<string> PermissionClaimTypes = new(StringComparer.Ordinal)
    {
        "scope",              // internal JWT
        "scp",                // Entra delegated, unmapped
        EntraScopeClaimType,  // Entra delegated, mapped
        "roles",              // Entra app roles, unmapped
        ClaimTypes.Role       // Entra app roles, mapped
    };

    /// <summary>
    /// True when any permission claim contains <paramref name="permission"/> as an
    /// exact, case-sensitive entry. Values may be space-separated lists
    /// ("quotes.read quotes.write"), as Entra issues them.
    /// </summary>
    public static bool HasPermission(ClaimsPrincipal user, string permission) =>
        user.Claims
            .Where(claim => PermissionClaimTypes.Contains(claim.Type))
            .SelectMany(claim => claim.Value.Split(
                ' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Contains(permission, StringComparer.Ordinal);
}
