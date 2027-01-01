using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ContentStorage.Infrastructure;

/// <summary>Registration entry point for the ContentStorage module, called by the API.</summary>
public static class ContentStorageModule
{
    public static IServiceCollection AddContentStorageModule(
        this IServiceCollection services, IConfiguration configuration)
    {
        // Later: blob storage and the IContentEncryptor implementation.
        return services;
    }
}
