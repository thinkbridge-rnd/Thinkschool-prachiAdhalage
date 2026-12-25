using System.Text;
using System.Text.Json;
using Azure.Core;
using Microsoft.Extensions.Options;

namespace QuotesGateway;

/// <summary>
/// Gets the Entra access token for the Quotes API from the gateway's Managed
/// Identity (in Azure: the Container App's identity endpoint, no secret) and
/// caches it until 5 minutes before it expires.
///
/// The token itself is never logged. Once per process its non-secret claims
/// (audience, issuer, client id, idtyp, roles, expiry) are logged as evidence
/// of which identity calls the API.
/// </summary>
public sealed class ManagedIdentityTokenProvider(
    TokenCredential credential,
    IOptions<GatewayOptions> options,
    TimeProvider time,
    ILogger<ManagedIdentityTokenProvider> logger)
{
    private static readonly TimeSpan RefreshMargin = TimeSpan.FromMinutes(5);
    private readonly SemaphoreSlim _lock = new(1, 1);
    private AccessToken? _cached;
    private bool _claimsLogged;

    public async ValueTask<string> GetTokenAsync(CancellationToken cancellationToken)
    {
        if (_cached is { } fresh && fresh.ExpiresOn - RefreshMargin > time.GetUtcNow())
            return fresh.Token;

        await _lock.WaitAsync(cancellationToken);
        try
        {
            if (_cached is { } again && again.ExpiresOn - RefreshMargin > time.GetUtcNow())
                return again.Token;

            var token = await credential.GetTokenAsync(
                new TokenRequestContext([options.Value.TokenScope]), cancellationToken);
            _cached = token;
            LogClaimsOnce(token);
            return token.Token;
        }
        finally
        {
            _lock.Release();
        }
    }

    private void LogClaimsOnce(AccessToken token)
    {
        if (_claimsLogged)
            return;
        _claimsLogged = true;

        try
        {
            var parts = token.Token.Split('.');
            using var payload = JsonDocument.Parse(Base64UrlDecode(parts[1]));
            var root = payload.RootElement;
            string Claim(string name) => root.TryGetProperty(name, out var value)
                ? value.ValueKind == JsonValueKind.Array
                    ? string.Join(' ', value.EnumerateArray().Select(v => v.ToString()))
                    : value.ToString()
                : "(none)";

            logger.LogInformation(
                "Managed Identity token acquired for {Scope}: aud {Audience}, iss {Issuer}, azp {ClientId}, oid {ObjectId}, idtyp {TokenType}, roles {Roles}, expires {ExpiresOn:O}.",
                options.Value.TokenScope, Claim("aud"), Claim("iss"), Claim("azp") is "(none)" ? Claim("appid") : Claim("azp"),
                Claim("oid"), Claim("idtyp"), Claim("roles"), token.ExpiresOn);
        }
        catch (Exception ex) when (ex is FormatException or JsonException or IndexOutOfRangeException)
        {
            logger.LogInformation("Managed Identity token acquired for {Scope}, expires {ExpiresOn:O}.", options.Value.TokenScope, token.ExpiresOn);
        }
    }

    private static string Base64UrlDecode(string value)
    {
        var padded = value.Replace('-', '+').Replace('_', '/');
        padded += (padded.Length % 4) switch { 2 => "==", 3 => "=", _ => string.Empty };
        return Encoding.UTF8.GetString(Convert.FromBase64String(padded));
    }
}
