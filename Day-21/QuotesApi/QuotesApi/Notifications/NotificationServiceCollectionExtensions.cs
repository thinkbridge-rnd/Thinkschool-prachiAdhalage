using Azure.Communication.Email;
using Microsoft.Extensions.Options;
using QuotesApi.Configuration;

namespace QuotesApi.Notifications;

public static class NotificationServiceCollectionExtensions
{
    /// <summary>
    /// Day 18/19: the pieces that send the new-quote email (owner lookup, email
    /// builder, sender). Day 19: they are used by the "email-notifications"
    /// consumer; the outbox and its worker moved to Messaging/.
    /// </summary>
    public static IServiceCollection AddQuoteEmail(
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

        // Singleton: stateless, only reads options.
        services.AddSingleton<QuoteNotificationEmailFactory>();
        // Scoped: uses the scoped DbContext.
        services.AddScoped<IOwnerEmailResolver, OwnerEmailResolver>();

        var options = configuration.GetSection(EmailOptions.SectionName).Get<EmailOptions>() ?? new EmailOptions();

        if (options.Provider == EmailProvider.Acs)
        {
            // Singleton: EmailClient is thread-safe and caches its Entra token.
            // Microsoft Entra sign-in, no key: az login locally, Managed Identity in Azure.
            services.AddSingleton(sp =>
            {
                var email = sp.GetRequiredService<IOptions<EmailOptions>>().Value;
                return new EmailClient(
                    new Uri(email.Endpoint!),
                    AzureCredentialFactory.Create(email.Credential, email.TenantId, email.ManagedIdentityClientId));
            });
            services.AddSingleton<IEmailSender, AcsEmailSender>();
        }
        else
        {
            services.AddSingleton<IEmailSender, LoggingEmailSender>();
        }

        return services;
    }
}
