namespace QuotesApi.Configuration;

/// <summary>
/// Day 17: every call to the API must carry a Microsoft Entra access token
/// issued to an allowed Managed Identity (the Quotes gateway), bound from the
/// "ManagedIdentityCaller" section. Off by default (local development and
/// tests); switched on in Azure with environment variables. Only public
/// identifiers live here: a Managed Identity has no secret to store.
/// </summary>
public sealed record ManagedIdentityCallerOptions
{
    public const string SectionName = "ManagedIdentityCaller";

    /// <summary>Name of the bearer scheme that validates the caller's token.</summary>
    public const string SchemeName = "ManagedIdentityCaller";

    /// <summary>When true, a request without a valid caller token gets 401 (403 if the caller is not allowed).</summary>
    public bool Required { get; init; }

    /// <summary>App role the caller must hold in the API's app registration.</summary>
    public string RequiredRole { get; init; } = "Quotes.Gateway";

    /// <summary>
    /// Client (application) ids of the Managed Identities allowed to call the
    /// API, matched against the token's azp (v2) or appid (v1) claim.
    /// </summary>
    public string[] AllowedClientAppIds { get; init; } = [];

    /// <summary>
    /// Header in which the caller forwards the end user's own bearer token. The
    /// Authorization header holds the Managed Identity token, so the user's
    /// token travels here and is moved back into Authorization once the caller
    /// is verified; the existing user policies then run unchanged.
    /// </summary>
    public string UserTokenHeader { get; init; } = "X-User-Authorization";
}
