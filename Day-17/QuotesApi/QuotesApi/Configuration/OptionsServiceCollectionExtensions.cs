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
                .Configure(options => ApplyLegacyJwtKeys(options, configuration))
                .ValidateDataAnnotations()
                .Validate(
                    options => string.IsNullOrEmpty(options.SigningKey) || options.HasValidSigningKeyLength,
                    $"Jwt:SigningKey must be at least {JwtOptions.MinimumSigningKeyBytes} bytes.")
                .ValidateOnStart();

            services.AddOptions<EntraIdOptions>()
                .Bind(configuration.GetSection(EntraIdOptions.SectionName))
                .ValidateDataAnnotations()
                .ValidateOnStart();

            // Day 17: switching the Managed Identity requirement on without naming
            // the allowed caller would lock every client out; fail at startup instead.
            services.AddOptions<ManagedIdentityCallerOptions>()
                .Bind(configuration.GetSection(ManagedIdentityCallerOptions.SectionName))
                .Validate(
                    options => !options.Required || options.AllowedClientAppIds.Length > 0,
                    "ManagedIdentityCaller:AllowedClientAppIds must name at least one client id when Required is true.")
                .Validate(
                    options => !string.IsNullOrWhiteSpace(options.RequiredRole) && !string.IsNullOrWhiteSpace(options.UserTokenHeader),
                    "ManagedIdentityCaller:RequiredRole and UserTokenHeader must not be empty.")
                .ValidateOnStart();

            return services;
        }
    }

    // Older setting names (still used by local User Secrets and earlier days):
    //   Jwt:Secret           -> SigningKey
    //   Jwt:ExpiryMinutes    -> AccessTokenLifetime
    //   Jwt:RefreshTokenDays -> RefreshTokenLifetime
    // Each is used only when the new name is not set, so the new name always wins.
    // Options are records with init-only properties, so the values are copied in
    // through a temporary configuration bind.
    private static void ApplyLegacyJwtKeys(JwtOptions options, IConfiguration configuration)
    {
        var section = configuration.GetSection(JwtOptions.SectionName);
        var legacy = new Dictionary<string, string?>();

        if (string.IsNullOrEmpty(section[nameof(JwtOptions.SigningKey)]) &&
            !string.IsNullOrEmpty(section["Secret"]))
            legacy[nameof(JwtOptions.SigningKey)] = section["Secret"];

        if (section[nameof(JwtOptions.AccessTokenLifetime)] is null &&
            int.TryParse(section["ExpiryMinutes"], out var minutes))
            legacy[nameof(JwtOptions.AccessTokenLifetime)] = TimeSpan.FromMinutes(minutes).ToString();

        if (section[nameof(JwtOptions.RefreshTokenLifetime)] is null &&
            int.TryParse(section["RefreshTokenDays"], out var days))
            legacy[nameof(JwtOptions.RefreshTokenLifetime)] = TimeSpan.FromDays(days).ToString();

        if (legacy.Count == 0)
            return;

        new ConfigurationBuilder()
            .AddInMemoryCollection(legacy)
            .Build()
            .Bind(options);
    }
}
