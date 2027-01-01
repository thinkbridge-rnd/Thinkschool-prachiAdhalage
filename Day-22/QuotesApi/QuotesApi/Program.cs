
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
using QuotesApi.Recommendations;
using QuotesApi.Authors;
using QuotesApi.Configuration;
using QuotesApi.Notifications;
using QuotesApi.Messaging;
using QuotesApi.Caching;
using Microsoft.Extensions.Options;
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

// Typed HttpClient for the external quote service used by recommendations.
builder.Services.AddRecommendations(builder.Configuration);

// Lets Results.Problem / ProblemDetails responses use the standard RFC 7807 shape.
builder.Services.AddProblemDetails();

// Day 17: the Angular app on Azure Static Web Apps runs on another origin, so the
// browser needs CORS. Only the configured origins (Cors:AllowedOrigins, e.g. the
// SWA hostname and a custom domain) are allowed; none are configured by default.
// The frontend sends a JWT in the Authorization header, not cookies, so no
// AllowCredentials.
var corsOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
builder.Services.AddCors(options => options.AddDefaultPolicy(policy => policy
    .WithOrigins(corsOrigins)
    .WithMethods("GET", "POST", "DELETE")
    .WithHeaders("Authorization", "Content-Type")));

// Liveness probe for containers and orchestrators (GET /health). Built into
// ASP.NET Core; no extra package. Reports Healthy once the app is serving.
builder.Services.AddHealthChecks();

// Typed, validated configuration (JwtOptions, EntraIdOptions). Values come from
// (lowest to highest priority) appsettings.json -> appsettings.{Environment}.json
// -> User Secrets (Development only) -> environment variables -> command line.
// ValidateOnStart: a missing or invalid setting stops the app at startup.
builder.Services.AddQuotesOptions(builder.Configuration);

// Day 18: the new-quote email (owner lookup, email builder, ACS sender).
builder.Services.AddQuoteEmail(builder.Configuration);

// Day 19: POST /api/quotes writes a QuoteCreated event to the outbox in the
// quote's transaction; OutboxPublisherWorker publishes it to the Service Bus
// topic "quote-events"; the "email-notifications" and "audit-log"
// subscriptions are read by competing-consumer workers. See Messaging/.
builder.Services.AddQuoteMessaging(builder.Configuration, builder.Environment);

// Day 21: HybridCache (in-memory L1 + Redis L2 from ConnectionStrings:Redis)
// for GET /api/quotes. See Caching/QuoteCache.cs.
builder.Services.AddQuoteCache(builder.Configuration);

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
    .AddJwtBearer("EntraJwt")
    // Day 17: validates the Managed Identity token of the API's caller (the
    // Quotes gateway). Used only by ManagedIdentityCallerMiddleware, never as
    // the user identity. Same tenant and audience as EntraJwt, separate scheme
    // so the two results are never mixed up within one request.
    .AddJwtBearer(ManagedIdentityCallerOptions.SchemeName);

// The bearer handlers read the validated options from DI instead of raw
// configuration strings.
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

// Day 17: Entra access tokens issued to a Managed Identity for this API
// (aud = the API app registration's client id, v2 issuer of the tenant).
builder.Services.AddOptions<JwtBearerOptions>(ManagedIdentityCallerOptions.SchemeName)
    .Configure<IOptions<EntraIdOptions>>((options, entraIdOptions) =>
    {
        var entraId = entraIdOptions.Value;

        options.Authority = entraId.Authority;
        options.MapInboundClaims = false; // keep idtyp, azp, roles, oid, tid as issued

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

    // Every mutating collections endpoint: an authenticated caller holding the
    // write permission. Anonymous callers get 401, callers without it get 403.
    // Uses the same permission check as can-edit-quotes, so Entra tokens work too.
    options.AddPolicy(QuotesApi.Collections.CollectionExtensions.EditCollectionsPolicy, policy => policy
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


var app = builder.Build();

// Correlation must be outermost so the TraceId scope wraps the request summary
// and the ExceptionMiddleware error log. Existing order below it is unchanged.
app.UseMiddleware<CorrelationMiddleware>();
app.UseSerilogRequestLogging();
app.UseMiddleware<ExceptionMiddleware>();
// Day 17: before authentication, so a preflight (OPTIONS) is answered without a token.
app.UseCors();
// Day 17: the call to the API must carry the gateway's Managed Identity token
// (when ManagedIdentityCaller:Required is on). Before UseAuthentication: it
// verifies the caller, then hands the end user's token to the normal pipeline.
app.UseMiddleware<ManagedIdentityCallerMiddleware>();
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

    // Day 18: an extra local login with a real mailbox, to receive the new-quote
    // emails. Email and password come only from User Secrets (DevUser:Email,
    // DevUser:Password), never from a committed file. Skipped when not set.
    var devUserEmail = app.Configuration["DevUser:Email"];
    var devUserPassword = app.Configuration["DevUser:Password"];

    if (!string.IsNullOrWhiteSpace(devUserEmail) &&
        !string.IsNullOrWhiteSpace(devUserPassword) &&
        !await db.Users.AnyAsync(u => u.Email == devUserEmail))
    {
        db.Users.Add(new QuotesApi.Models.User(
            devUserEmail,
            BCrypt.Net.BCrypt.HashPassword(devUserPassword)));

        await db.SaveChangesAsync();
        app.Logger.LogInformation("Dev user {DevUser} created", QuotesApi.Notifications.EmailAddressMask.Mask(devUserEmail));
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

// Day 21: runs after migrations and the seeder, so lists cached in Redis by an
// earlier run (before those database changes) are never served.
await app.InitializeQuoteCacheAsync();

app.MapQuoteEndpoints();
app.MapCollectionEndpoints();
app.MapRecommendationEndpoints();
// Day 11: deliberately slow N+1 endpoint for profiling (see Authors/AuthorEndpoints.cs).
app.MapAuthorEndpoints();

app.MapAuthEndpoints();

// Day 19: demo endpoints (poison message, replay, dead-letter peek). Development only.
if (app.Environment.IsDevelopment())
{
    app.MapMessagingDevEndpoints();
    // Day 21: GET /api/dev/quote-cache/stats and POST /api/dev/quote-cache/reset.
    app.MapQuoteCacheDevEndpoints();
    // Day 22: switchable fake external quote service (circuit breaker demo).
    app.MapFakeQuoteServiceEndpoints();
}

// Anonymous so probes (docker, curl, Kubernetes) need no token.
app.MapHealthChecks("/health").AllowAnonymous();

app.Run();

public partial class Program { }
