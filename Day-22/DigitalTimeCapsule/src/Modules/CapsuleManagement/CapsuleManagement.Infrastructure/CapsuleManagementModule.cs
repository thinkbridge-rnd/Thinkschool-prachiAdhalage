using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace CapsuleManagement.Infrastructure;

/// <summary>Registration entry point for the CapsuleManagement module, called by the API.</summary>
public static class CapsuleManagementModule
{
    public static IServiceCollection AddCapsuleManagementModule(
        this IServiceCollection services, IConfiguration configuration)
    {
        // Later: the module's DbContext (own schema, outbox table),
        // ITimeCapsuleRepository, the unlock worker and the outbox dispatcher.
        return services;
    }
}
