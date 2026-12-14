using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;

namespace Sentry.AspNetCore.TestUtils;

public static class FakeSentryServer
{
    public static IHost CreateServer(IReadOnlyCollection<RequestHandler> handlers)
    {
        return TestServerHost.Start(builder => builder
            .UseDefaultServiceProvider(di => di.EnableValidation())
            .Configure(app =>
            {
                app.Use(async (context, next) =>
                {
                    var handler = handlers.FirstOrDefault(p => p.Path == context.Request.Path);

                    await (handler?.Handler(context) ?? next());
                });
            }));
    }

    public static IHost CreateServer()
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
