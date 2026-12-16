
using QuotesApi;
using QuotesApi.Collections;
using QuotesApi.Auth;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Authentication;
using System.IdentityModel.Tokens.Jwt;
using QuotesApi.Authorization;
using Microsoft.AspNetCore.Authorization;
var builder = WebApplication.CreateBuilder(args);

builder.Services.AddInfrastructure(builder.Configuration);


var jwtSecret = builder.Configuration["Jwt:Secret"]
    ?? throw new InvalidOperationException("JWT secret is missing.");

var tenantId = builder.Configuration["EntraId:TenantId"]
    ?? throw new InvalidOperationException("Entra tenant ID is missing.");

var entraClientId = builder.Configuration["EntraId:ClientId"]
    ?? throw new InvalidOperationException("Entra client ID is missing.");

var entraAudience = builder.Configuration["EntraId:Audience"]
    ?? throw new InvalidOperationException("Entra audience is missing.");

var entraAuthority =
    $"https://login.microsoftonline.com/{tenantId}/v2.0";

builder.Services
    .AddAuthentication(options =>
    {
        options.DefaultScheme = "DynamicBearer";
        options.DefaultChallengeScheme = "DynamicBearer";
    })
    .AddPolicyScheme("DynamicBearer", "Internal or Entra JWT", options =>
    {
        options.ForwardDefaultSelector = context =>
        {
            var authorization = context.Request.Headers.Authorization.ToString();

            if (!authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                return "InternalJwt";

            var token = authorization["Bearer ".Length..].Trim();

            try
            {
                var jwt = new JwtSecurityTokenHandler().ReadJwtToken(token);

                if (jwt.Issuer == entraAuthority)
                    return "EntraJwt";
            }
            catch (Exception)
            {
                // Invalid token will be rejected by the selected JWT handler.
            }

            return "InternalJwt";
        };
    })
    .AddJwtBearer("InternalJwt", options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = builder.Configuration["Jwt:Issuer"],

            ValidateAudience = true,
            ValidAudience = builder.Configuration["Jwt:Audience"],

            ValidateLifetime = true,
            ClockSkew = TimeSpan.Zero,

            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(
                Encoding.UTF8.GetBytes(jwtSecret))
        };
    })
    .AddJwtBearer("EntraJwt", options =>
    {
        options.Authority = entraAuthority;

        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = entraAuthority,

            ValidateAudience = true,
            ValidAudiences = new[]
            {
                entraClientId,
                entraAudience
            },

            ValidateLifetime = true,
            ValidateIssuerSigningKey = true
        };
    });

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("can-edit-quotes", policy =>
        policy.RequireClaim("scope", "quotes.write"));

    options.AddPolicy("delete-own-quote", policy =>
        policy.AddRequirements(new DeleteOwnQuoteRequirement()));

    // Every mutating collections endpoint: an authenticated caller holding the
    // write scope. Anonymous callers get 401, callers without the scope get 403.
    options.AddPolicy(QuotesApi.Collections.CollectionExtensions.EditCollectionsPolicy, policy =>
        policy.RequireAuthenticatedUser()
              .RequireClaim("scope", "quotes.write"));
});


// Authentication services
builder.Services.AddScoped<AuthService>();
builder.Services.AddScoped<JwtTokenService>();
builder.Services.AddScoped<RefreshTokenService>();
builder.Services.AddScoped<IAuthorizationHandler,DeleteOwnQuoteHandler>();


var app = builder.Build();

app.UseMiddleware<ExceptionMiddleware>();
app.UseAuthentication();
app.UseAuthorization();

await app.ApplyMigrationsAsync();


if (app.Environment.IsDevelopment())
{
    using var scope = app.Services.CreateScope();

    var db = scope.ServiceProvider
        .GetRequiredService<QuotesApi.Data.QuotesDbContext>();

    if (!await db.Users.AnyAsync(u => u.Email == "test@example.com"))
    {
        var passwordHash = BCrypt.Net.BCrypt.HashPassword("TestPassword123!");

        db.Users.Add(new QuotesApi.Models.User(
            "test@example.com",
            passwordHash));

        await db.SaveChangesAsync();
    }
}

app.MapQuoteEndpoints();
app.MapCollectionEndpoints();

app.MapAuthEndpoints();

app.Run();

public partial class Program { }
