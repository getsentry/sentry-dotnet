using Microsoft.AspNetCore.Http;
using Sentry.Extensibility;
using Sentry.Internal.Http;

namespace Sentry.AspNetCore.Tunnel;

/// <summary>
/// Answers the browser SDK's <c>tunnel: true</c>: a POST to a path derived from an allowed DSN.
/// </summary>
internal sealed class ManagedTunnel : IDisposable
{
    private static readonly TimeSpan ForwardTimeout = TimeSpan.FromSeconds(30);

    private readonly SentryAspNetCoreOptions _options;
    private readonly HttpClient _client;
    private readonly Dictionary<string, TunnelDsn> _allowedDsns;
    private readonly HashSet<string> _paths;
    private readonly PathString _basePath;

    private ManagedTunnel(SentryAspNetCoreOptions options, Dictionary<string, TunnelDsn> allowedDsns)
    {
        _options = options;
        _allowedDsns = allowedDsns;
        _paths = allowedDsns.Values.Select(dsn => dsn.TunnelPath).ToHashSet(StringComparer.Ordinal);
        _basePath = NormalizeBasePath(options.Tunnel.BasePath);
        _client = CreateClient(options);
    }

    internal IReadOnlyCollection<string> Paths => _paths;

    public static ManagedTunnel? Create(SentryAspNetCoreOptions options)
    {
        var allowedDsns = new Dictionary<string, TunnelDsn>(StringComparer.Ordinal);
        foreach (var allowedDsn in options.Tunnel.AllowedDsns.Prepend(options.SettingLocator.TryGetDsn()).OfType<string>())
        {
            if (TunnelDsn.TryParse(allowedDsn) is { } dsn)
            {
                allowedDsns.TryAdd(dsn.Normalized, dsn);
            }
            else
            {
                options.LogWarning("Sentry tunnel: ignoring an invalid DSN.");
            }
        }

        if (allowedDsns.Count == 0)
        {
            options.LogWarning("Sentry tunnel: not serving the tunnel, since there is no DSN to forward envelopes to.");
            return null;
        }

        try
        {
            var tunnel = new ManagedTunnel(options, allowedDsns);
            options.LogInfo("Sentry tunnel: serving {0}", string.Join(", ", tunnel._paths.Select(path => tunnel._basePath + path)));
            return tunnel;
        }
        catch (Exception e)
        {
            options.LogError(e, "Sentry tunnel: not serving the tunnel, since its HTTP client could not be created.");
            return null;
        }
    }

    public Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        if (!IsTunnelRequest(context.Request))
        {
            return next(context);
        }

        // The hosting layer started this request's Activity before any middleware. Drop it like an OpenTelemetry filter.
        if (Activity.Current is { } activity)
        {
            activity.IsAllDataRequested = false;
            activity.ActivityTraceFlags &= ~ActivityTraceFlags.Recorded;
        }

        return TunnelForwarder.ForwardAsync(context, _client, ResolveTarget, _options);
    }

    private bool IsTunnelRequest(HttpRequest request)
    {
        if (!HttpMethods.IsPost(request.Method))
        {
            return false;
        }

        var path = request.Path;
        if (_basePath.HasValue && !path.StartsWithSegments(_basePath, out path))
        {
            return false;
        }

        var value = path.Value;
        if (value is { Length: > 1 } && value[^1] == '/')
        {
            value = value[..^1];
        }

        return value is not null && _paths.Contains(value);
    }

    private TunnelDsn? ResolveTarget(TunnelDsn dsn) => _allowedDsns.GetValueOrDefault(dsn.Normalized);

    private static PathString NormalizeBasePath(string? basePath)
    {
        var path = (basePath?.StartsWith("./", StringComparison.Ordinal) == true ? basePath[1..] : basePath ?? "")
            .TrimEnd('/');
        return path.Length == 0 ? PathString.Empty : new PathString(path.StartsWith('/') ? path : $"/{path}");
    }

    internal static HttpClient CreateClient(SentryOptions options)
    {
        var suppliedHandler = options.CreateHttpMessageHandler?.Invoke();
        if (suppliedHandler is HttpClientHandler httpClientHandler)
        {
            DefaultSentryHttpClientFactory.Configure(httpClientHandler, options);
        }

        var handler = suppliedHandler ?? new SocketsHttpHandler
        {
            Proxy = options.HttpProxy,
            ActivityHeadersPropagator = null, // Turns off trace headers and spans
            UseCookies = false,
        };
        return new HttpClient(handler, disposeHandler: suppliedHandler is null) { Timeout = ForwardTimeout };
    }

    public void Dispose() => _client.Dispose();
}
