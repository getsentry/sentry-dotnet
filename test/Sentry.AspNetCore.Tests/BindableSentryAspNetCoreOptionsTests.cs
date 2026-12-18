using Microsoft.Extensions.Configuration;

namespace Sentry.AspNetCore.Tests;

public class BindableSentryAspNetCoreOptionsTests()
    : BindableTests<SentryAspNetCoreOptions>(nameof(SentryAspNetCoreOptions.Tunnel))
{
    [Fact]
    public void BindableProperties_MatchOptionsProperties()
    {
        var actual = GetPropertyNames<BindableSentryAspNetCoreOptions>();
        AssertPropertiesMatchOptions(actual);
    }

    [Fact]
    public void ApplyTo_SetsOptionsFromConfig()
    {
        // Arrange
        var actual = new SentryAspNetCoreOptions();
        var bindable = new BindableSentryAspNetCoreOptions();

        // Act
        Fixture.Config.Bind(bindable);
        bindable.ApplyTo(actual);

        // Assert
        AssertContainsExpectedPropertyValues(actual);
    }
}

public class BindableSentryTunnelOptionsTests : BindableTests<SentryTunnelOptions>
{
    [Fact]
    public void BindableProperties_MatchOptionsProperties()
    {
        var actual = GetPropertyNames<BindableSentryAspNetCoreOptions.TunnelOptions>();
        AssertPropertiesMatchOptions(actual);
    }

    [Fact]
    public void ApplyTo_SetsOptionsFromConfig()
    {
        // Arrange
        var actual = new SentryTunnelOptions();
        var bindable = new BindableSentryAspNetCoreOptions.TunnelOptions();

        // Act
        Fixture.Config.Bind(bindable);
        bindable.ApplyTo(actual);

        // Assert
        AssertContainsExpectedPropertyValues(actual);
    }

    [Fact]
    public void ApplyTo_NotConfigured_KeepsExistingValues()
    {
        var options = new SentryTunnelOptions { Enabled = true, AllowedDsns = ["https://browser@o1.ingest.sentry.io/2"], BasePath = "/app" };

        new BindableSentryAspNetCoreOptions.TunnelOptions().ApplyTo(options);

        options.Enabled.Should().BeTrue();
        options.AllowedDsns.Should().Equal("https://browser@o1.ingest.sentry.io/2");
        options.BasePath.Should().Be("/app");
    }

    [Fact]
    public void ApplyTo_Configured_ReplacesExistingValues()
    {
        var options = new SentryTunnelOptions { AllowedDsns = ["https://browser@o1.ingest.sentry.io/2"], BasePath = "/app" };
        var bindable = new BindableSentryAspNetCoreOptions.TunnelOptions
        {
            AllowedDsns = ["https://other@o1.ingest.sentry.io/3"],
            BasePath = "/other",
        };

        bindable.ApplyTo(options);

        options.AllowedDsns.Should().Equal("https://other@o1.ingest.sentry.io/3");
        options.BasePath.Should().Be("/other");
    }

    [Fact]
    public void Configure_TunnelSection_AppliesToOptions()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string>
            {
                ["Tunnel:Enabled"] = "true",
                ["Tunnel:AllowedDsns:0"] = "https://browser@o1.ingest.sentry.io/2",
                ["Tunnel:AllowedDsns:1"] = "https://other@o1.ingest.sentry.io/3",
                ["Tunnel:BasePath"] = "/app",
            })
            .Build();
        var options = new SentryAspNetCoreOptions();

        new SentryAspNetCoreOptionsSetup(config).Configure(options);

        options.Tunnel.Enabled.Should().BeTrue();
        options.Tunnel.AllowedDsns.Should().Equal(
            "https://browser@o1.ingest.sentry.io/2",
            "https://other@o1.ingest.sentry.io/3");
        options.Tunnel.BasePath.Should().Be("/app");
    }

    [Fact]
    public void Configure_NoTunnelSection_LeavesTunnelDisabled()
    {
        var options = new SentryAspNetCoreOptions();

        new SentryAspNetCoreOptionsSetup(new ConfigurationBuilder().Build()).Configure(options);

        options.Tunnel.Enabled.Should().BeFalse();
        options.Tunnel.AllowedDsns.Should().BeEmpty();
    }
}
