using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using QuotesApi.Configuration;
using QuotesApi.Messaging;

namespace Quotes.Tests.Unit.Messaging;

/// <summary>
/// Day 20: the relay's settings are checked at startup (AddQuoteMessaging),
/// and the crash switch for the live demo only exists in Development.
/// </summary>
public sealed class OutboxOptionsTests
{
    [Fact]
    public void Defaults_AreValid_AndNoFaultsAreInjected()
    {
        using var services = Build(Environments.Production);

        services.GetRequiredService<IOptions<OutboxOptions>>().Value.SimulateCrashAfterPublish.Should().BeFalse();
        services.GetRequiredService<IOutboxFaultInjector>().Should().BeOfType<NoOutboxFaults>();
    }

    [Theory]
    [InlineData("00:00:30", "00:00:30")]
    [InlineData("00:00:20", "00:01:00")]
    public void LockDuration_MustBeLongerThanPublishTimeout(string lockDuration, string publishTimeout)
    {
        using var services = Build(Environments.Development, new()
        {
            ["Outbox:LockDuration"] = lockDuration,
            ["Outbox:PublishTimeout"] = publishTimeout
        });

        var read = () => services.GetRequiredService<IOptions<OutboxOptions>>().Value;

        read.Should().Throw<OptionsValidationException>()
            .WithMessage("*LockDuration must be longer than Outbox:PublishTimeout*");
    }

    [Fact]
    public void SimulateCrashAfterPublish_IsRefusedOutsideDevelopment_AndInjectsNothing()
    {
        using var services = Build(Environments.Production, new() { ["Outbox:SimulateCrashAfterPublish"] = "true" });

        var read = () => services.GetRequiredService<IOptions<OutboxOptions>>().Value;

        read.Should().Throw<OptionsValidationException>().WithMessage("*Development only*");
        services.GetRequiredService<IOutboxFaultInjector>().Should().BeOfType<NoOutboxFaults>(
            "even if validation were skipped, production never gets the crashing injector");
    }

    [Fact]
    public void SimulateCrashAfterPublish_InDevelopment_RegistersTheCrashingInjector()
    {
        using var services = Build(Environments.Development, new() { ["Outbox:SimulateCrashAfterPublish"] = "true" });

        services.GetRequiredService<IOptions<OutboxOptions>>().Value.SimulateCrashAfterPublish.Should().BeTrue();
        services.GetRequiredService<IOutboxFaultInjector>().Should().BeOfType<CrashAfterPublishFaultInjector>();
    }

    private static ServiceProvider Build(string environmentName, Dictionary<string, string?>? settings = null)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings ?? [])
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddQuoteMessaging(configuration, new TestEnvironment(environmentName));
        return services.BuildServiceProvider();
    }

    private sealed class TestEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "QuotesApi";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
