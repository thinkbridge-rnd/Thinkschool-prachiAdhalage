using System.ComponentModel.DataAnnotations;
using System.Text;

namespace QuotesApi.Configuration;

/// <summary>
/// Settings for the API's own (internal) JWTs, bound from the "Jwt" section.
/// SigningKey is a secret: it comes from User Secrets locally and from an
/// environment variable (e.g. an Azure Key Vault reference) in production,
/// never from appsettings*.json.
/// </summary>
public sealed record JwtOptions
{
    public const string SectionName = "Jwt";

    /// <summary>HS256 needs a key of at least 256 bits.</summary>
    public const int MinimumSigningKeyBytes = 32;

    [Required]
    public string SigningKey { get; init; } = string.Empty;

    [Required]
    public string Issuer { get; init; } = string.Empty;

    [Required]
    public string Audience { get; init; } = string.Empty;

    [Range(typeof(TimeSpan), "00:01:00", "1.00:00:00")]
    public TimeSpan AccessTokenLifetime { get; init; }

    [Range(typeof(TimeSpan), "1.00:00:00", "90.00:00:00")]
    public TimeSpan RefreshTokenLifetime { get; init; }

    public bool HasValidSigningKeyLength =>
        Encoding.UTF8.GetByteCount(SigningKey) >= MinimumSigningKeyBytes;

    // Records print every property in ToString(); keep the key out of any
    // log line or exception message that happens to include this object.
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append($"SigningKey = ***, Issuer = {Issuer}, Audience = {Audience}, ");
        builder.Append($"AccessTokenLifetime = {AccessTokenLifetime}, RefreshTokenLifetime = {RefreshTokenLifetime}");
        return true;
    }
}
