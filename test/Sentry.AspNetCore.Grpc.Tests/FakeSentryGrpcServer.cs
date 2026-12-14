using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Sentry.AspNetCore.TestUtils;

namespace Sentry.AspNetCore.Grpc.Tests;

public static class FakeSentryGrpcServer
{
    public static IHost CreateServer<TService, TRequest, TResponse>
        (IReadOnlyCollection<GrpcRequestHandler<TRequest, TResponse>> handlers)
        where TService : class
        where TRequest : class
        where TResponse : class
    {
        return TestServerHost.Start(builder => builder
            .ConfigureServices(services =>
            {
                services.AddGrpc(options =>
                {
                    options.Interceptors.Add<SentryGrpcTestInterceptor>();
                });

                foreach (var handler in handlers)
                {
                    services.AddSingleton(handler);
                }
            })
            .Configure(app =>
            {
                app.UseRouting();
                app.UseEndpoints(endpoints =>
                {
                    endpoints.MapGrpcService<TService>();
                });
            }));
    }
}
