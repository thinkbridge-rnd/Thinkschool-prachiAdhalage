namespace QuotesApi.Configuration;

public static class OptionsServiceCollectionExtensions
{
    // C# 14 extension block: groups the options registrations as members of IServiceCollection.
    extension(IServiceCollection services)
    {
        /// <summary>
        /// Binds and validates every typed options section. ValidateOnStart makes
        /// the host refuse to start with a clear OptionsValidationException when a
        /// required setting is missing or invalid, instead of failing on first use.
        /// </summary>
        public IServiceCollection AddQuotesOptions(IConfiguration configuration)
        {
            services.AddOptions<JwtOptions>()
                .Bind(configuration.GetSection(JwtOptions.SectionName))
                .ValidateDataAnnotations()
                .Validate(
                    options => string.IsNullOrEmpty(options.SigningKey) || options.HasValidSigningKeyLength,
                    $"Jwt:SigningKey must be at least {JwtOptions.MinimumSigningKeyBytes} bytes.")
                .ValidateOnStart();

            services.AddOptions<EntraIdOptions>()
                .Bind(configuration.GetSection(EntraIdOptions.SectionName))
                .ValidateDataAnnotations()
                .ValidateOnStart();

            return services;
        }
    }
}
