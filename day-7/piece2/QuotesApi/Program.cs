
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
using Azure.Monitor.OpenTelemetry.AspNetCore;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using QuotesApi.Diagnostics;
using QuotesApi.Resilience;
using QuotesApi.Seed;
var builder = WebApplication.CreateBuilder(args);
var applicationInsightsConnectionString =
    builder.Configuration["APPLICATIONINSIGHTS_CONNECTION_STRING"];
var exportToAzureMonitor = !string.IsNullOrWhiteSpace(applicationInsightsConnectionString);

// Serilog forwards to registered providers only when Azure logging is enabled.
// Remove the default providers in that case to avoid a second console output.
if (exportToAzureMonitor)
    builder.Logging.ClearProviders();

// Serilog replaces the default logging providers. ILogger<T> injection is
// unchanged: Microsoft.Extensions.Logging calls are routed into Serilog.
// Levels and console formatting come from the "Serilog" configuration section;
// ReadFrom.Services picks up any ILogEventSink registered in DI (used by tests).
builder.Services.AddSerilog((services, loggerConfiguration) => loggerConfiguration
    .ReadFrom.Configuration(builder.Configuration)
    .ReadFrom.Services(services)
    .Enrich.FromLogContext()
    .Enrich.WithProperty("Application", builder.Environment.ApplicationName)
    .Enrich.WithProperty("Environment", builder.Environment.EnvironmentName),
    writeToProviders: exportToAzureMonitor);

// OpenTelemetry distributed tracing. Every request becomes a trace; EF Core
// commands, outbound HttpClient calls and our custom spans nest under it.
var otlpEndpoint = builder.Configuration["OpenTelemetry:Otlp:Endpoint"];
if (string.IsNullOrWhiteSpace(otlpEndpoint))
    otlpEndpoint = builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"];
var includeSqlText = builder.Environment.IsDevelopment();

var telemetry = builder.Services.AddOpenTelemetry()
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
    })
    .WithMetrics(metrics =>
    {
        metrics
            .AddAspNetCoreInstrumentation()
            .AddHttpClientInstrumentation()
            // Polly resilience metrics (retries, circuit state, timeouts) emitted
            // by Microsoft.Extensions.Http.Resilience.
            .AddMeter("Polly")
            .AddMeter("System.Runtime");
    });

// Azure Monitor distro: exports traces, metrics and logs to Application Insights
// on the same OpenTelemetry providers configured above (one call only; a second
// UseAzureMonitor throws). Enabled only when the connection string is supplied
// (in Azure: Key Vault reference -> Container Apps secret -> env var), so local
// runs and tests without it keep working with no Azure exporter.
if (exportToAzureMonitor)
{
    builder.Services.Configure<OpenTelemetryLoggerOptions>(options =>
    {
        options.IncludeFormattedMessage = true;
        options.ParseStateValues = true;
        options.IncludeScopes = true;
    });
    telemetry.UseAzureMonitor(options =>
    {
        options.ConnectionString = applicationInsightsConnectionString;
        // Keep every trace (the distro defaults to 5 traces/second), so request
        // telemetry and the POST /api/quotes response-time alert see all calls.
        options.TracesPerSecond = null;
        options.SamplingRatio = 1.0F;
        // The trace-based log filter drops .NET 10 records whose trace flags
        // contain both Recorded and RandomTraceId.
        options.EnableTraceBasedLogsSampler = false;
    });
    // Preserve the existing parent-based sampling (honour an incoming unsampled
    // traceparent); registered after UseAzureMonitor so it replaces its sampler.
    builder.Services.ConfigureOpenTelemetryTracerProvider(tracing =>
        tracing.SetSampler(new ParentBasedSampler(new AlwaysOnSampler())));
}

builder.Services.AddInfrastructure(builder.Configuration);

// Day 5: resilient outbound HTTP client ("my-service") with retry +
// circuit breaker + timeout. See Resilience/ExternalServiceResilience.cs.
builder.Services.AddExternalServiceClient(builder.Configuration);


var jwtSecret = builder.Configuration["Jwt:SigningKey"]
    ?? builder.Configuration["Jwt:Secret"]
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

// Day 7 window functions: historical quotes with fixed timestamps.
// Off by default (integration tests also run as Development); turn on with
//   dotnet run -- --Seed:Enabled=true
if (app.Configuration.GetValue<bool>("Seed:Enabled"))
{
    using var scope = app.Services.CreateScope();

    var db = scope.ServiceProvider
        .GetRequiredService<QuotesApi.Data.QuotesDbContext>();

    var ownerEmail = app.Configuration["Seed:OwnerEmail"] ?? "test@example.com";
    var owner = await db.Users.SingleOrDefaultAsync(u => u.Email == ownerEmail)
        ?? throw new InvalidOperationException(
            $"Seed owner '{ownerEmail}' does not exist; seed the user first.");

    var seedFile = Path.GetFullPath(Path.Combine(
        app.Environment.ContentRootPath,
        app.Configuration["Seed:FilePath"] ?? QuoteSeeder.DefaultFilePath));

    var seeded = await QuoteSeeder.SeedAsync(db, seedFile, owner.Id.ToString());

    app.Logger.LogInformation(
        "Quote seed from {SeedFile}: {Added} added, {Skipped} already present",
        seedFile, seeded.Added, seeded.Skipped);
}

app.MapQuoteEndpoints();
app.MapCollectionEndpoints();

app.MapAuthEndpoints();

app.Run();

public partial class Program { }
