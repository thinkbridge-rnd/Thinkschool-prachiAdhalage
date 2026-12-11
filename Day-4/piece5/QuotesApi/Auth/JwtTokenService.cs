
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.IdentityModel.Tokens;
using Microsoft.Extensions.Configuration;
using QuotesApi.Common;
using QuotesApi.Models;

namespace QuotesApi.Auth;

public class JwtTokenService
{
    private readonly IConfiguration _configuration;
    private readonly IClock _clock;

    public JwtTokenService(
        IConfiguration configuration,
        IClock clock)
    {
        _configuration = configuration;
        _clock = clock;
    }

    public (string Token, int ExpiresIn) GenerateToken(User user)
    {
        // Jwt:SigningKey is what the deployed Container App supplies (Jwt__SigningKey
        // secret reference); Jwt:Secret remains the local/test fallback.
        var secret = _configuration["Jwt:SigningKey"]
            ?? _configuration["Jwt:Secret"]
            ?? throw new InvalidOperationException(
                "JWT secret is missing.");

        if (Encoding.UTF8.GetByteCount(secret) < 32)
        {
            throw new InvalidOperationException(
                "JWT secret must be at least 32 bytes.");
        }

        var key = new SymmetricSecurityKey(
            Encoding.UTF8.GetBytes(secret));

        var credentials = new SigningCredentials(
            key,
            SecurityAlgorithms.HmacSha256);

        var expiryMinutes = _configuration.GetValue<int>(
            "Jwt:ExpiryMinutes");

        if (expiryMinutes <= 0)
        {
            throw new InvalidOperationException(
                "JWT expiry must be greater than zero.");
        }

        var expiresAt = _clock.UtcNow.UtcDateTime.AddMinutes(expiryMinutes);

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
            issuer: _configuration["Jwt:Issuer"],
            audience: _configuration["Jwt:Audience"],
            claims: claims,
            expires: expiresAt,
            signingCredentials: credentials);

        return (
            new JwtSecurityTokenHandler().WriteToken(token),

            expiryMinutes * 60
        );
    }
}
