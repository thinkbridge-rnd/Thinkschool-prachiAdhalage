using Azure.Communication.Email;
using Azure.Identity;
using Microsoft.Extensions.Options;
using QuotesApi.Configuration;

namespace QuotesApi.Notifications;

public static class NotificationServiceCollectionExtensions
{
    /// <summary>
    /// Day 18: new-quote email notifications (outbox + background worker).
    /// </summary>
    public static IServiceCollection AddQuoteNotifications(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddOptions<EmailOptions>()
            .Bind(configuration.GetSection(EmailOptions.SectionName))
            .ValidateDataAnnotations()
            .Validate(
                o => o.Provider != EmailProvider.Acs ||
                     (Uri.TryCreate(o.Endpoint, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps),
                "Email:Endpoint must be the https endpoint of the Communication Services resource when Email:Provider is Acs.")
            .Validate(
                o => o.Provider != EmailProvider.Acs || !string.IsNullOrWhiteSpace(o.SenderAddress),
                "Email:SenderAddress is required when Email:Provider is Acs.")
            .ValidateOnStart();

        // Singleton: one in-memory wake-up channel shared by every request and the worker.
        services.AddSingleton<QuoteNotificationSignal>();
        // Singleton: stateless, only reads options.
        services.AddSingleton<QuoteNotificationEmailFactory>();
        // Scoped: both use the scoped DbContext.
        services.AddScoped<IOwnerEmailResolver, OwnerEmailResolver>();
        services.AddScoped<QuoteNotificationProcessor>();

        var options = configuration.GetSection(EmailOptions.SectionName).Get<EmailOptions>() ?? new EmailOptions();

        if (options.Provider == EmailProvider.Acs)
        {
            // Singleton: EmailClient is thread-safe and meant to be reused (it
            // also caches the Entra token until it expires).
            // Microsoft Entra sign-in, no key or connection string:
            // locally your `az login`, in Azure the Container App's Managed Identity.
            services.AddSingleton(sp =>
            {
                var email = sp.GetRequiredService<IOptions<EmailOptions>>().Value;
                return new EmailClient(new Uri(email.Endpoint!), CreateCredential(email));
            });
            services.AddSingleton<IEmailSender, AcsEmailSender>();
        }
        else
        {
            services.AddSingleton<IEmailSender, LoggingEmailSender>();
        }

        if (options.Enabled)
        {
            services.AddHostedService<QuoteNotificationWorker>();

            // The host waits this long for ExecuteAsync to return on shutdown.
            // Longer than one send, so the email in progress can finish.
            services.Configure<HostOptions>(host =>
            {
                var needed = options.SendTimeout + TimeSpan.FromSeconds(10);
                if (host.ShutdownTimeout < needed)
                    host.ShutdownTimeout = needed;
            });
        }

        return services;
    }

    private static Azure.Core.TokenCredential CreateCredential(EmailOptions email)
    {
        var tenantId = string.IsNullOrWhiteSpace(email.TenantId) ? null : email.TenantId;
        var clientId = string.IsNullOrWhiteSpace(email.ManagedIdentityClientId) ? null : email.ManagedIdentityClientId;

        return email.Credential switch
        {
            EmailCredential.AzureCli => new AzureCliCredential(new AzureCliCredentialOptions { TenantId = tenantId }),
            EmailCredential.ManagedIdentity => clientId is null
                ? new ManagedIdentityCredential(ManagedIdentityId.SystemAssigned)
                : new ManagedIdentityCredential(ManagedIdentityId.FromUserAssignedClientId(clientId)),
            _ => new DefaultAzureCredential(new DefaultAzureCredentialOptions
            {
                TenantId = tenantId,
                ManagedIdentityClientId = clientId
            })
        };
    }
}
