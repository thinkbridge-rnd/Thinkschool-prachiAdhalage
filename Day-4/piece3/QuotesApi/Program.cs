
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
using Serilog;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using QuotesApi.Diagnostics;
using QuotesApi.Recommendations;
var builder = WebApplication.CreateBuilder(args);

// Serilog replaces the default logging providers. ILogger<T> injection is
// unchanged: Microsoft.Extensions.Logging calls are routed into Serilog.
// Levels and console formatting come from the "Serilog" configuration section;
// ReadFrom.Services picks up any ILogEventSink registered in DI (used by tests).
builder.Services.AddSerilog((services, loggerConfiguration) => loggerConfiguration
    .ReadFrom.Configuration(builder.Configuration)
    .ReadFrom.Services(services)
    .Enrich.FromLogContext()
    .Enrich.WithProperty("Application", builder.Environment.ApplicationName)
    .Enrich.WithProperty("Environment", builder.Environment.EnvironmentName));

// OpenTelemetry distributed tracing. Every request becomes a trace; EF Core
// commands, outbound HttpClient calls and our custom spans nest under it.
var otlpEndpoint = builder.Configuration["OpenTelemetry:Otlp:Endpoint"];
if (string.IsNullOrWhiteSpace(otlpEndpoint))
    otlpEndpoint = builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"];
var includeSqlText = builder.Environment.IsDevelopment();

builder.Services.AddOpenTelemetry()
    .ConfigureResource(resource => resource
        .AddService(
            serviceName: builder.Environment.ApplicationName,
            serviceVersion: typeof(Program).Assembly.GetName().Version?.ToString())
        .AddAttributes(
        [
            new KeyValuePair<string, object>(
                "deployment.environment.name",
                builder.Environment.EnvironmentName)
        ]))
    .WithTracing(tracing =>
    {
        tracing
            .AddSource(QuotesTelemetry.ActivitySourceName)
            .AddAspNetCoreInstrumentation()
            .AddEntityFrameworkCoreInstrumentation(options =>
            {
                // Parameter values are never recorded (SetDbQueryParameters stays false).
                // The instrumentation always emits sanitized SQL text; outside
                // Development it is removed so SQL is only visible locally.
                if (!includeSqlText)
                {
                    options.EnrichWithIDbCommand = (activity, _) =>
                    {
                        activity.SetTag("db.query.text", null);
                        activity.SetTag("db.statement", null);
                    };
                }
            })
            .AddHttpClientInstrumentation();

        // Export only when a collector endpoint is configured, so tests and
        // environments without Jaeger don't try to send spans anywhere.
        if (!string.IsNullOrWhiteSpace(otlpEndpoint))
            tracing.AddOtlpExporter(otlp => otlp.Endpoint = new Uri(otlpEndpoint));
    });

builder.Services.AddInfrastructure(builder.Configuration);

// Typed HttpClient for the external quote service used by recommendations.
builder.Services.AddRecommendations(builder.Configuration);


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
});


// Authentication services
builder.Services.AddScoped<AuthService>();
builder.Services.AddScoped<JwtTokenService>();
builder.Services.AddScoped<RefreshTokenService>();
builder.Services.AddScoped<IAuthorizationHandler,DeleteOwnQuoteHandler>();


var app = builder.Build();

// Correlation must be outermost so the TraceId scope wraps the request summary
// and the ExceptionMiddleware error log. Existing order below it is unchanged.
app.UseMiddleware<CorrelationMiddleware>();
app.UseSerilogRequestLogging();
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
app.MapRecommendationEndpoints();
app.MapCollectionEndpoints();

app.MapAuthEndpoints();

app.Run();

public partial class Program { }
