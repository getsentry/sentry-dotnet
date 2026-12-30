using Sentry.Extensibility;
using Sentry.Http;
using Sentry.Infrastructure;
using Sentry.Internal.Http;

namespace Sentry.Internal;

internal class SdkComposer
{
    private readonly SentryOptions _options;
    private readonly BackpressureMonitor? _backpressureMonitor;

    public SdkComposer(SentryOptions options, BackpressureMonitor? backpressureMonitor)
    {
        ArgumentNullException.ThrowIfNull(options);

        _options = options;
        if (options.Dsn is null)
        {
            throw new ArgumentException("No DSN defined in the SentryOptions");
        }
        _backpressureMonitor = backpressureMonitor;
    }

    private ITransport CreateTransport()
    {
        _options.LogDebug("Creating transport.");

        // Start from either the transport given on options, or create a new HTTP transport.
        var transport = _options.Transport ?? new LazyHttpTransport(_options, _backpressureMonitor);

        // When a cache directory path is given, wrap the transport in a caching transport.
        if (!string.IsNullOrWhiteSpace(_options.CacheDirectoryPath))
        {
            _options.LogDebug("Cache directory path is specified.");

            if (_options.DisableFileWrite)
            {
                _options.LogInfo("File write has been disabled via the options. Skipping caching transport creation.");
            }
            else
            {
                _options.LogDebug("File writing is enabled, wrapping transport in caching transport.");
                try
                {
                    transport = CachingTransport.Create(transport, _options);
                }
                catch (Exception e)
                {
                    _options.LogError(e, "Failed to set up offline caching in '{0}'. Envelopes won't be cached.",
                        _options.CacheDirectoryPath);
                }
            }
        }
        else
        {
            _options.LogDebug("No cache directory path specified. Skipping caching transport creation.");
        }

        _options.SettingLocator.ResolveSpotlight();

        // Wrap the transport with the Spotlight one that double sends the envelope: Sentry + Spotlight
        if (_options.EnableSpotlight)
        {
            var environment = _options.ScopeDefaults.Environment;
            if (string.Equals(environment, Constants.ProductionEnvironmentSetting, StringComparison.OrdinalIgnoreCase))
            {
                _options.LogWarning("""
                                    [Spotlight] It seems you're not in dev mode because environment is set to 'production'.
                                    Do you really want to have Spotlight enabled?
                                    You can set a different environment via SENTRY_ENVIRONMENT env var or programatically during Init.
                                    Docs on Environment: https://docs.sentry.io/platforms/dotnet/configuration/environments/
                                    """);
            }
            else
            {
                _options.LogInfo("Connecting to Spotlight at {0}", _options.SpotlightUrl);
            }
            if (!Uri.TryCreate(_options.SpotlightUrl, UriKind.Absolute, out var spotlightUrl))
            {
                throw new InvalidOperationException("Invalid option for SpotlightUrl: " + _options.SpotlightUrl);
            }
            var spotlightTransport = new SpotlightHttpTransport(transport, _options, _options.GetHttpClient(), spotlightUrl, SystemClock.Clock);
            _options.SpotlightTransport = spotlightTransport;
            transport = spotlightTransport;
        }

        // Always persist the transport on the options, so other places can pick it up where necessary.
        _options.Transport = transport;

        return transport;
    }

    public IBackgroundWorker CreateBackgroundWorker()
    {
        if (_options.BackgroundWorker is { } worker)
        {
            _options.LogDebug("Using IBackgroundWorker set through options: {0}.",
                worker.GetType().Name);

            return worker;
        }

        var transport = CreateTransport();

        return new BackgroundWorker(transport, _options, _backpressureMonitor);
    }
}
