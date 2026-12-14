using Microsoft.AspNetCore.Hosting;

namespace Sentry.AspNetCore.TestUtils;

// Allows integration tests the include the background worker and mock only the HTTP bits
public class AspNetSentrySdkTestFixture : SentrySdkTestFixture
{
    protected Action<SentryAspNetCoreOptions> Configure;

    protected Action<IWebHostBuilder> AfterConfigureBuilder;

    protected override void ConfigureBuilder(IWebHostBuilder builder)
    {
        var sentry = FakeSentryServer.CreateServer();
        var sentryHttpClient = sentry.CreateClient();
        _ = builder.UseSentry(options =>
        {
            options.Dsn = ValidDsn;
            options.SentryHttpClientFactory = new DelegateHttpClientFactory(_ => sentryHttpClient);

            Configure?.Invoke(options);
        });

        AfterConfigureBuilder?.Invoke(builder);
    }
}
