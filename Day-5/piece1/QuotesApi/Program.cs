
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
using QuotesApi.Configuration;
using Microsoft.Extensions.Options;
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


// Typed, validated configuration. Values come from (lowest to highest priority)
// appsettings.json -> appsettings.{Environment}.json -> User Secrets (Development
// only) -> environment variables -> command-line arguments.
builder.Services.AddQuotesOptions(builder.Configuration);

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
                var entraId = context.RequestServices
                    .GetRequiredService<IOptions<EntraIdOptions>>().Value;

                if (jwt.Issuer == entraId.Authority)
                    return "EntraJwt";
            }
            catch (Exception)
            {
                // Invalid token will be rejected by the selected JWT handler.
            }

            return "InternalJwt";
        };
    })
    .AddJwtBearer("InternalJwt")
    .AddJwtBearer("EntraJwt");

// The bearer handlers read the validated options from DI instead of raw
// configuration strings, so a missing or short key fails at startup.
builder.Services.AddOptions<JwtBearerOptions>("InternalJwt")
    .Configure<IOptions<JwtOptions>>((options, jwtOptions) =>
    {
        var jwt = jwtOptions.Value;

        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwt.Issuer,

            ValidateAudience = true,
            ValidAudience = jwt.Audience,

            ValidateLifetime = true,
            ClockSkew = TimeSpan.Zero,

            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(
                Encoding.UTF8.GetBytes(jwt.SigningKey))
        };
    });

builder.Services.AddOptions<JwtBearerOptions>("EntraJwt")
    .Configure<IOptions<EntraIdOptions>>((options, entraIdOptions) =>
    {
        var entraId = entraIdOptions.Value;

        options.Authority = entraId.Authority;

        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = entraId.Authority,

            ValidateAudience = true,
            ValidAudiences = new[]
            {
                entraId.ClientId,
                entraId.Audience
            },

            ValidateLifetime = true,
            ValidateIssuerSigningKey = true
        };
    });

builder.Services.AddAuthorization(options =>
{
    // Accepts quotes.write from internal "scope", Entra "scp" (mapped or not)
    // and Entra app roles. Requires an authenticated user, so a missing token
    // still yields 401 and a token without the permission yields 403.
    options.AddPolicy("can-edit-quotes", policy => policy
        .RequireAuthenticatedUser()
        .RequireAssertion(context =>
            QuotesPermissions.HasPermission(context.User, QuotesPermissions.QuotesWrite)));

    options.AddPolicy("delete-own-quote", policy =>
        policy.AddRequirements(new DeleteOwnQuoteRequirement()));
});


// Authentication services
builder.Services.AddScoped<AuthService>();
builder.Services.AddScoped<JwtTokenService>();
builder.Services.AddScoped<RefreshTokenService>();
builder.Services.AddScoped<IAuthorizationHandler,DeleteOwnQuoteHandler>();

// Liveness probe for containers and orchestrators (GET /health). Built into
// ASP.NET Core; no extra package. Reports Healthy once the app is serving.
builder.Services.AddHealthChecks();


var app = builder.Build();

// ValidateOnStart normally runs when the host starts (app.Run). Migrations and
// seeding run before that, so validate here to fail before touching the database.
await app.Services.GetRequiredService<IAsyncStartupValidator>().ValidateAsync(CancellationToken.None);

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
app.MapCollectionEndpoints();

app.MapAuthEndpoints();

// Anonymous so probes (docker, curl, Kubernetes) need no token.
app.MapHealthChecks("/health").AllowAnonymous();

app.Run();

public partial class Program { }
