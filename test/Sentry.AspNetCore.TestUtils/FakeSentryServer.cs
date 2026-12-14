using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;

namespace Sentry.AspNetCore.TestUtils;

public static class FakeSentryServer
{
    public static TestServer CreateServer(IReadOnlyCollection<RequestHandler> handlers)
    {
        var host = TestServerHost.Start(builder => builder
            .UseDefaultServiceProvider(di => di.EnableValidation())
            .Configure(app =>
            {
                app.Use(async (context, next) =>
                {
                    var handler = handlers.FirstOrDefault(p => p.Path == context.Request.Path);

                    await (handler?.Handler(context) ?? next());
                });
            }));

        return host.GetTestServer();
    }

    public static TestServer CreateServer()
    {
        return CreateServer(new[]
        {
            new RequestHandler
            {
                Path = "/store",
                Handler = c => c.Response.WriteAsync(SentryResponses.SentryOkResponseBody)
            }
        });
    }
}
