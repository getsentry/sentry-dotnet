using System;
using Microsoft.Extensions.Options;
#if !PLATFORM_NEUTRAL
using Microsoft.Maui.Networking;
#endif
using Sentry.Infrastructure;

namespace Sentry.Maui.Internal;

internal class SentryMauiOptionsSetup : IConfigureOptions<SentryMauiOptions>
{
#if MACOS
    private readonly IConnectivity? _connectivity;

    // The AppKit platform from maui-labs registers its Essentials implementations in the container, but only sets up
    // the static Essentials APIs (like Connectivity.Current) after Sentry has been configured
    public SentryMauiOptionsSetup(IServiceProvider services) =>
        _connectivity = services.GetService<IConnectivity>();
#endif

    public void Configure(SentryMauiOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

#if __ANDROID__ || __IOS__
        options.Native.AttachScreenshot = options.AttachScreenshot;
#endif

        // NOTE: Anything set here will overwrite options set by the user.
        //       For option defaults that can be changed, use the constructor in SentryMauiOptions instead.

        // Global Mode makes sense for client apps
        options.IsGlobalModeEnabled = true;

        // So debug logs are visible in both Rider and Visual Studio
        if (options is { Debug: true, DiagnosticLogger: null })
        {
            options.DiagnosticLogger = new ConsoleAndTraceDiagnosticLogger(options.DiagnosticLevel);
        }

        // We'll use an event processor to set things like SDK name
        options.AddEventProcessor(new SentryMauiEventProcessor(options));
#if WINDOWS
        // Android and iOS get these from the native SDK integrations in Sentry
        options.DeviceLogAttributes = new(() => MauiLogAttributes.Create(options.DiagnosticLogger));
#endif

        if (options.AttachScreenshot)
        {
            options.AddEventProcessor(new SentryMauiScreenshotProcessor(options));
        }

#if MACOS
        if (_connectivity is not null)
        {
            options.NetworkStatusListener = new MauiNetworkStatusListener(_connectivity, options);
        }
#elif !PLATFORM_NEUTRAL
        // We can use MAUI's network connectivity information to inform the CachingTransport when we're offline.
        options.NetworkStatusListener = new MauiNetworkStatusListener(Connectivity.Current, options);
#endif
    }
}
