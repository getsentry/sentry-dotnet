using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Sentry.AspNetCore.Tunnel;

namespace Sentry.AspNetCore;

/// <summary>
/// Middleware that can forward Sentry envelopes.
/// </summary>
/// <seealso href="https://docs.sentry.io/platforms/javascript/troubleshooting/#dealing-with-ad-blockers"/>
public class SentryTunnelMiddleware : IMiddleware
{
    private readonly string[] _allowedHosts;

    /// <summary>
    /// Middleware that can forward Sentry envelopes.
    /// </summary>
    /// <seealso href="https://docs.sentry.io/platforms/javascript/troubleshooting/#dealing-with-ad-blockers"/>
    public SentryTunnelMiddleware(string[] allowedHosts)
    {
        _allowedHosts = allowedHosts;
    }

    /// <inheritdoc />
    public Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        var response = context.Response;
        var headers = response.Headers;
        var request = context.Request;
        if (request.Method == "OPTIONS")
        {
            if (request.Headers.TryGetValue("Origin", out var origin) && !string.IsNullOrEmpty(origin))
            {
                headers.Append("Access-Control-Allow-Origin", (string)origin!);
            }

            headers.Append("Access-Control-Allow-Headers", "Origin, X-Requested-With, Content-Type, Accept");
            headers.Append("Access-Control-Allow-Methods", "POST, OPTIONS");
            headers.Append("Access-Control-Allow-Credentials", "true");
            response.StatusCode = 200;
            return Task.CompletedTask;
        }

        var client = context.RequestServices.GetRequiredService<IHttpClientFactory>().CreateClient("SentryTunnel");
        var options = context.RequestServices.GetService<IOptions<SentryAspNetCoreOptions>>()?.Value;

        // The app configures this client. Its timeout mustn't count the upload, and its handlers may resend the body.
        return TunnelForwarder.ForwardAsync(context, client, ResolveTarget, options, bufferBody: true);
    }

    private TunnelDsn? ResolveTarget(TunnelDsn dsn) =>
        _allowedHosts.Contains(dsn.Host, StringComparer.OrdinalIgnoreCase) || IsSentryHost(dsn.Host)
            ? dsn.ToHttpsWithoutPortOrPath()
            : null;

    private static bool IsSentryHost(string host) =>
        host.EndsWith(".sentry.io", StringComparison.OrdinalIgnoreCase) ||
        host.Equals("sentry.io", StringComparison.OrdinalIgnoreCase);
}
