
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.IdentityModel.Tokens;
using Microsoft.Extensions.Options;
using QuotesApi.Configuration;
using QuotesApi.Common;
using QuotesApi.Models;

namespace QuotesApi.Auth;

public class JwtTokenService
{
    private readonly JwtOptions _options;
    private readonly IClock _clock;

    // IOptions: the token settings are read once and do not need per-request
    // reload (the bearer handler's signing key is fixed at startup anyway).
    public JwtTokenService(
        IOptions<JwtOptions> options,
        IClock clock)
    {
        _options = options.Value;
        _clock = clock;
    }

    public (string Token, int ExpiresIn) GenerateToken(User user)
    {
        // SigningKey presence/length and the lifetime range are validated at
        // startup (JwtOptions + ValidateOnStart), so no checks are needed here.
        var key = new SymmetricSecurityKey(
            Encoding.UTF8.GetBytes(_options.SigningKey));

        var credentials = new SigningCredentials(
            key,
            SecurityAlgorithms.HmacSha256);

        var expiresAt = _clock.UtcNow.UtcDateTime.Add(_options.AccessTokenLifetime);
        // Claims represent the user's identity and permissions within the token.
        var claims = new[]
        {
            new Claim(
                ClaimTypes.NameIdentifier,
                user.Id.ToString()),

            new Claim(
                ClaimTypes.Email,
                user.Email),

            new Claim("scope", "quotes.write")
        };

        var token = new JwtSecurityToken(
            issuer: _options.Issuer,
            audience: _options.Audience,
            claims: claims,
            expires: expiresAt,
            signingCredentials: credentials);

        return (
            new JwtSecurityTokenHandler().WriteToken(token),

            (int)_options.AccessTokenLifetime.TotalSeconds
        );
    }
}
