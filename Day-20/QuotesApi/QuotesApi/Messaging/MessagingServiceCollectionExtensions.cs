using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.Options;
using QuotesApi.Configuration;

namespace QuotesApi.Messaging;

public static class MessagingServiceCollectionExtensions
{
    /// <summary>
    /// Day 19: transactional outbox -> Service Bus topic "quote-events" ->
    /// two subscriptions ("email-notifications", "audit-log"), each read by a
    /// competing-consumer worker. With Transport = InMemory (default) the
    /// outbox publisher calls both handlers directly and no Azure is needed.
    /// </summary>
    public static IServiceCollection AddQuoteMessaging(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        services.AddOptions<OutboxOptions>()
            .Bind(configuration.GetSection(OutboxOptions.SectionName))
            .ValidateDataAnnotations()
            // Day 20: a claim must outlive one publish, or a second relay
            // takes the row over while the first is still sending it.
            .Validate(
                o => o.LockDuration > o.PublishTimeout,
                "Outbox:LockDuration must be longer than Outbox:PublishTimeout.")
            // Day 20: the crash switch kills the process; never outside Development.
            .Validate(
                o => !o.SimulateCrashAfterPublish || environment.IsDevelopment(),
                "Outbox:SimulateCrashAfterPublish is allowed in Development only.")
            .ValidateOnStart();

        services.AddOptions<MessagingOptions>()
            .Bind(configuration.GetSection(MessagingOptions.SectionName))
            .ValidateDataAnnotations()
            .Validate(
                o => o.Transport != MessagingTransport.ServiceBus ||
                     (!string.IsNullOrWhiteSpace(o.FullyQualifiedNamespace) && !o.FullyQualifiedNamespace.Contains("://")),
                "Messaging:FullyQualifiedNamespace (host name only, e.g. sb-quotes-day19.servicebus.windows.net) is required when Messaging:Transport is ServiceBus.")
            .ValidateOnStart();

        // Singleton: one wake-up channel shared by every request and the publisher.
        services.AddSingleton<OutboxSignal>();
        // Scoped: all use the scoped DbContext.
        services.AddScoped<OutboxProcessor>();
        services.AddScoped<ProcessedMessageStore>();
        services.AddScoped<QuoteCreatedEmailHandler>();
        services.AddScoped<QuoteCreatedAuditHandler>();

        var outbox = configuration.GetSection(OutboxOptions.SectionName).Get<OutboxOptions>() ?? new OutboxOptions();
        var messaging = configuration.GetSection(MessagingOptions.SectionName).Get<MessagingOptions>() ?? new MessagingOptions();
        var email = configuration.GetSection(EmailOptions.SectionName).Get<EmailOptions>() ?? new EmailOptions();

        // Day 20: crash points inside the relay. No faults unless the live
        // demo switch is on (and only in Development; validated above).
        if (outbox.SimulateCrashAfterPublish && environment.IsDevelopment())
            services.AddSingleton<IOutboxFaultInjector, CrashAfterPublishFaultInjector>();
        else
            services.AddSingleton<IOutboxFaultInjector>(NoOutboxFaults.Instance);

        if (messaging.Transport == MessagingTransport.ServiceBus)
        {
            // Singletons: ServiceBusClient owns the AMQP connection and is
            // meant to live for the whole app; the sender is thread-safe.
            services.AddSingleton(sp =>
            {
                var o = sp.GetRequiredService<IOptions<MessagingOptions>>().Value;
                return new ServiceBusClient(
                    o.FullyQualifiedNamespace,
                    AzureCredentialFactory.Create(o.Credential, o.TenantId, o.ManagedIdentityClientId),
                    new ServiceBusClientOptions { Identifier = o.ResolveInstanceName() });
            });
            services.AddSingleton(sp =>
                sp.GetRequiredService<ServiceBusClient>()
                    .CreateSender(sp.GetRequiredService<IOptions<MessagingOptions>>().Value.TopicName));
            services.AddSingleton<IEventPublisher, ServiceBusEventPublisher>();

            if (messaging.EnableConsumers)
            {
                // Dev only: lets POST /api/dev/messaging/poison?kind=always-fails
                // show Service Bus dead-lettering after max delivery count.
                var allowSimulatedFailures = environment.IsDevelopment();

                services.AddHostedService(sp => new ServiceBusConsumerWorker<QuoteCreatedEmailHandler>(
                    sp.GetRequiredService<ServiceBusClient>(),
                    sp.GetRequiredService<IServiceScopeFactory>(),
                    sp.GetRequiredService<IOptions<MessagingOptions>>().Value,
                    messaging.EmailSubscription,
                    QuoteCreatedEmailHandler.Name,
                    allowSimulatedFailures,
                    sp.GetRequiredService<ILogger<ServiceBusConsumerWorker<QuoteCreatedEmailHandler>>>()));

                services.AddHostedService(sp => new ServiceBusConsumerWorker<QuoteCreatedAuditHandler>(
                    sp.GetRequiredService<ServiceBusClient>(),
                    sp.GetRequiredService<IServiceScopeFactory>(),
                    sp.GetRequiredService<IOptions<MessagingOptions>>().Value,
                    messaging.AuditSubscription,
                    QuoteCreatedAuditHandler.Name,
                    allowSimulatedFailures,
                    sp.GetRequiredService<ILogger<ServiceBusConsumerWorker<QuoteCreatedAuditHandler>>>()));
            }
        }
        else
        {
            services.AddSingleton<IEventPublisher, InMemoryEventPublisher>();
        }

        if (outbox.Enabled)
            services.AddHostedService<OutboxPublisherWorker>();

        // The host waits this long for every hosted service to stop. Longer
        // than one publish or one email send, so the one in progress finishes.
        services.Configure<HostOptions>(host =>
        {
            var longest = outbox.PublishTimeout > email.SendTimeout ? outbox.PublishTimeout : email.SendTimeout;
            var needed = longest + TimeSpan.FromSeconds(10);
            if (host.ShutdownTimeout < needed)
                host.ShutdownTimeout = needed;
        });

        return services;
    }
}
