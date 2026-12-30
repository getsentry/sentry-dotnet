using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Sentry.AspNetCore.Tunnel;

/// <summary>
/// Puts the managed tunnel ahead of the app's middleware, so routing, authentication, CORS and antiforgery don't see
/// tunnel requests.
/// </summary>
internal sealed class SentryTunnelStartupFilter : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        var options = app.ApplicationServices.GetService<IOptions<SentryAspNetCoreOptions>>()?.Value;
        if (options is { Tunnel.Enabled: true } && ManagedTunnel.Create(options) is { } tunnel)
        {
            app.ApplicationServices.GetService<IHostApplicationLifetime>()?.ApplicationStopped.Register(tunnel.Dispose);
            app.Use(tunnel.InvokeAsync);
        }

        next(app);
    };
}
