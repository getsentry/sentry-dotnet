namespace Sentry.AspNetCore.Tests;

public class SentryAspNetCoreOptionsTests
{
    [Fact]
    public void ConfigureTunnel_CalledAgain_KeepsEarlierValues()
    {
        var options = new SentryAspNetCoreOptions();

        options.ConfigureTunnel(tunnel => tunnel.Enabled = true);
        options.ConfigureTunnel(tunnel => tunnel.BasePath = "/app");

        options.Tunnel.Enabled.Should().BeTrue();
        options.Tunnel.BasePath.Should().Be("/app");
    }

    [Fact]
    public void ConfigureTunnel_OnlyDsnsAdded_LeavesTunnelDisabled()
    {
        var options = new SentryAspNetCoreOptions();

        options.ConfigureTunnel(tunnel => tunnel.AllowedDsns.Add("https://browser@o1.ingest.sentry.io/2"));

        options.Tunnel.Enabled.Should().BeFalse();
    }

    [Fact]
    public void PublicProperties_AreNotExperimental()
    {
        typeof(SentryAspNetCoreOptions).GetProperties()
            .Where(p => p.IsDefined(typeof(ExperimentalAttribute)) || p.PropertyType.IsDefined(typeof(ExperimentalAttribute)))
            .Select(p => p.Name)
            .Should().BeEmpty("apps that source-generate the binding of these options would no longer compile");
    }
}
