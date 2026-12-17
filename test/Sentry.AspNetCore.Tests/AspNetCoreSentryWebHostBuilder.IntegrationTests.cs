using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Hosting;
using Sentry.AspNetCore.TestUtils;

namespace Sentry.AspNetCore.Tests;

[Collection(nameof(SentrySdkCollection))]
public class SentryWebHostBuilderExtensionsIntegrationTests : AspNetSentrySdkTestFixture
{
    [Fact]
    public void UseSentry_ValidDsnString_EnablesSdk()
    {
        _ = BuildHost(web => web.UseSentry(ValidDsn));

        try
        {
            Assert.True(SentrySdk.IsEnabled);
        }
        finally
        {
            SentrySdk.Close();
        }
    }

    [SkippableFact]
    public void UseSentry_NoDsnProvided_ThrowsException()
    {
#if SENTRY_DSN_DEFINED_IN_ENV
        Skip.If(true, "This test only works when the DSN is not configured as an environment variable.");
#endif
        Assert.Throws<ArgumentNullException>(() => BuildHost(web => web.UseSentry()));
    }

    [SkippableFact]
    public void UseSentry_DisableDsnString_DisabledSdk()
    {
#if SENTRY_DSN_DEFINED_IN_ENV
        Skip.If(true, "This test only works when the DSN is not configured as an environment variable.");
#endif
        _ = BuildHost(web => web.UseSentry(Sentry.SentryConstants.DisableSdkDsnValue));

        Assert.False(SentrySdk.IsEnabled);
    }

    private static IHost BuildHost(Action<IWebHostBuilder> configure) =>
        Host.CreateDefaultBuilder()
            .ConfigureWebHostDefaults(web => configure(web.UseStartup<Startup>()))
            .Build();
}
