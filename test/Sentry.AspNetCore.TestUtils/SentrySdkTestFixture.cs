using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Sentry.AspNetCore.TestUtils;

public abstract class SentrySdkTestFixture : IDisposable
{
    private IHost _host;

    public HttpClient HttpClient { get; set; }
    public IServiceProvider ServiceProvider { get; set; }

    public Action<IServiceCollection> ConfigureServices { get; set; }
    public Action<IApplicationBuilder> ConfigureApp { get; set; }
    public Action<IWebHostBuilder> ConfigureWebHost { get; set; }

    public LastExceptionFilter LastExceptionFilter { get; private set; }

    public IReadOnlyCollection<RequestHandler> Handlers { get; set; } = new[]
    {
        new RequestHandler
        {
            Path = "/",
            Response = "home"
        },
        new RequestHandler
        {
            Path = "/throw",
            Handler = _ => throw new Exception("test error")
        }
    };

    protected virtual void Build(string environment = default)
    {
        _host = TestServerHost.Start(builder => ConfigureHost(builder, environment));
        HttpClient = _host.GetTestClient();
        ServiceProvider = _host.Services;
        LastExceptionFilter = ServiceProvider.GetRequiredService<LastExceptionFilter>();
    }

    private void ConfigureHost(IWebHostBuilder builder, string environment)
    {
        if (!string.IsNullOrWhiteSpace(environment))
        {
            builder.UseEnvironment(environment);
        }

        _ = builder.ConfigureServices(s =>
        {
            var lastException = new LastExceptionFilter();
            _ = s.AddSingleton<IStartupFilter>(lastException);
            _ = s.AddSingleton(lastException);

            ConfigureServices?.Invoke(s);
        });
        _ = builder.Configure(app =>
        {
            ConfigureApp?.Invoke(app);
            _ = app.Use(async (context, next) =>
            {
                var handler = Handlers.FirstOrDefault(p => p.Path == context.Request.Path);

                await (handler?.Handler(context) ?? next());
            });
        });

        ConfigureWebHost?.Invoke(builder);
        ConfigureBuilder(builder);
    }

    protected virtual void ConfigureBuilder(IWebHostBuilder builder)
    {

    }

    public virtual void Dispose()
    {
        HttpClient?.Dispose();
        _host?.Dispose();
        SentrySdk.Close();
    }
}
