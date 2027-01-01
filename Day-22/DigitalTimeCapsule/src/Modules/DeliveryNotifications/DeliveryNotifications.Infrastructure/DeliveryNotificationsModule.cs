using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace DeliveryNotifications.Infrastructure;

/// <summary>Registration entry point for the DeliveryNotifications module, called by the API.</summary>
public static class DeliveryNotificationsModule
{
    public static IServiceCollection AddDeliveryNotificationsModule(
        this IServiceCollection services, IConfiguration configuration)
    {
        // Later: the CapsuleUnlocked handler, the NotificationDelivery table
        // and the IEmailSender implementation.
        return services;
    }
}
