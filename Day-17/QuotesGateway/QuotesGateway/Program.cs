using Azure;
using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.Options;
using QuotesGateway;
using Yarp.ReverseProxy.Configuration;
using Yarp.ReverseProxy.Forwarder;
using Yarp.ReverseProxy.Transforms;

// Day 17: Quotes gateway. The browser (Angular on Static Web Apps) calls this
// app; it forwards /api/* to the Quotes API with
//   Authorization: Bearer <Entra token of this app's Managed Identity>
//   X-User-Authorization: <the user's own bearer token, if any>
// so the call to the API carries a Managed Identity token and no secret is
// stored anywhere. The API checks the caller (ManagedIdentityCallerMiddleware)
// and then applies its usual user policies to the forwarded user token.

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddOptions<GatewayOptions>()
    .Bind(builder.Configuration.GetSection(GatewayOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services.AddSingleton(TimeProvider.System);
// System-assigned identity unless a user-assigned client id is configured.
// Tests replace this registration with a fake credential.
builder.Services.AddSingleton<TokenCredential>(sp =>
{
    var clientId = sp.GetRequiredService<IOptions<GatewayOptions>>().Value.ManagedIdentityClientId;
    return string.IsNullOrWhiteSpace(clientId)
        ? new ManagedIdentityCredential(ManagedIdentityId.SystemAssigned)
        : new ManagedIdentityCredential(ManagedIdentityId.FromUserAssignedClientId(clientId));
});
builder.Services.AddSingleton<ManagedIdentityTokenProvider>();

var gateway = builder.Configuration.GetSection(GatewayOptions.SectionName).Get<GatewayOptions>() ?? new GatewayOptions();

builder.Services.AddCors(cors => cors.AddDefaultPolicy(policy => policy
    .WithOrigins(gateway.AllowedOrigins)
    .WithMethods("GET", "POST", "DELETE")
    .WithHeaders("Authorization", "Content-Type")
    .WithExposedHeaders("Location")));

builder.Services.AddReverseProxy()
    .LoadFromMemory(
        [
            new RouteConfig
            {
                RouteId = "quotes-api",
                ClusterId = "quotes-api",
                Match = new RouteMatch { Path = "/api/{**catch-all}" }
            }
        ],
        [
            new ClusterConfig
            {
                ClusterId = "quotes-api",
                Destinations = new Dictionary<string, DestinationConfig>
                {
                    // Validated at startup (ValidateOnStart); the fallback only lets the host build.
                    ["primary"] = new() { Address = string.IsNullOrEmpty(gateway.UpstreamAddress) ? "http://invalid.local" : gateway.UpstreamAddress }
                },
                HttpRequest = new ForwarderRequestConfig { ActivityTimeout = gateway.UpstreamTimeout }
            }
        ])
    .AddTransforms(transforms =>
    {
        var userHeader = transforms.Services.GetRequiredService<IOptions<GatewayOptions>>().Value.UserTokenHeader;

        transforms.AddRequestTransform(context =>
        {
            // The user's token moves to the user header. A user header sent by
            // the client is dropped, so only this gateway can set it.
            var userToken = RequestTransform.TakeHeader(context, "Authorization");
            RequestTransform.RemoveHeader(context, userHeader);
            if (!string.IsNullOrWhiteSpace(userToken))
                context.ProxyRequest.Headers.TryAddWithoutValidation(userHeader, userToken.ToString());

            // CORS is answered by this gateway for the browser; without Origin the
            // API adds no CORS headers of its own.
            RequestTransform.RemoveHeader(context, "Origin");

            // The Managed Identity token, fetched by the middleware below.
            var token = (string)context.HttpContext.Items[TokenItemKey]!;
            context.ProxyRequest.Headers.Authorization = new("Bearer", token);
            return ValueTask.CompletedTask;
        });

        // Defence in depth: never pass the API's CORS headers through. The
        // gateway's CORS middleware writes its own when the response starts
        // (after this transform), so the browser sees exactly one set.
        transforms.AddResponseTransform(context =>
        {
            foreach (var header in context.HttpContext.Response.Headers.Keys
                         .Where(h => h.StartsWith("Access-Control-", StringComparison.OrdinalIgnoreCase))
                         .ToList())
            {
                context.HttpContext.Response.Headers.Remove(header);
            }
            return ValueTask.CompletedTask;
        });
    });

var app = builder.Build();

app.UseCors();

app.MapGet("/health", () => Results.Ok(new { status = "Healthy" }));

// Get the Managed Identity token before proxying, so a failure becomes a clear
// 503 problem for the browser instead of a bare 502 from the proxy.
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/api") && !HttpMethods.IsOptions(context.Request.Method))
    {
        try
        {
            var provider = context.RequestServices.GetRequiredService<ManagedIdentityTokenProvider>();
            context.Items[TokenItemKey] = await provider.GetTokenAsync(context.RequestAborted);
        }
        catch (Exception ex) when (ex is AuthenticationFailedException or CredentialUnavailableException or RequestFailedException)
        {
            context.RequestServices.GetRequiredService<ILogger<Program>>()
                .LogError("Could not get a Managed Identity token for the Quotes API: {Error}", ex.GetType().Name);
            await Results.Problem(
                title: "The Quotes API is unavailable.",
                detail: "The gateway could not authenticate to the Quotes API.",
                statusCode: StatusCodes.Status503ServiceUnavailable).ExecuteAsync(context);
            return;
        }
    }
    await next(context);
});

app.MapReverseProxy();

app.Run();

public partial class Program
{
    internal const string TokenItemKey = "QuotesGateway.ManagedIdentityToken";
}
