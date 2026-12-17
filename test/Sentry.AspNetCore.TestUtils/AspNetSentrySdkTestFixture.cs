using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Hosting;

namespace Sentry.AspNetCore.TestUtils;

// Allows integration tests the include the background worker and mock only the HTTP bits
public class AspNetSentrySdkTestFixture : SentrySdkTestFixture
{
    protected Action<SentryAspNetCoreOptions> Configure;

    protected Action<IWebHostBuilder> AfterConfigureBuilder;

    private IHost _sentry;

    protected override void ConfigureBuilder(IWebHostBuilder builder)
    {
        _sentry = FakeSentryServer.CreateServer();
        var sentryHttpClient = _sentry.GetTestClient();
        _ = builder.UseSentry(options =>
        {
            options.Dsn = ValidDsn;
            options.SentryHttpClientFactory = new DelegateHttpClientFactory(_ => sentryHttpClient);

            Configure?.Invoke(options);
        });

        AfterConfigureBuilder?.Invoke(builder);
    }

    public override void Dispose()
    {
        base.Dispose();
        _sentry?.Dispose();
    }
}
