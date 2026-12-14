using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Hosting;

namespace Sentry.AspNetCore.TestUtils;

public static class TestServerHost
{
    public static IHost Start(Action<IWebHostBuilder> configure)
    {
        var host = new HostBuilder()
            .ConfigureWebHost(builder =>
            {
                builder.UseTestServer();
                configure(builder);
            })
            .Build();
        host.Start();
        return host;
    }
}
