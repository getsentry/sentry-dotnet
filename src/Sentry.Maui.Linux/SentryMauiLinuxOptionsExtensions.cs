using System.Runtime.Versioning;
using Microsoft.Maui.LifecycleEvents;
using Sentry.Maui.Internal;

namespace Sentry.Maui;

/// <summary>
/// Methods to hook into MAUI on Linux, using the GTK4 platform from maui-labs.
/// </summary>
public static class SentryMauiLinuxOptionsExtensions
{
    /// <summary>
    /// Hooks into the lifecycle of the GTK4 platform, so Sentry can create breadcrumbs for MAUI events
    /// and knows when the app shuts down.
    /// </summary>
    [SupportedOSPlatform("linux")]
    public static SentryMauiOptions AddLinuxGtkIntegration(this SentryMauiOptions options)
    {
        options.AddIntegrationLifecycleEvents(events => events.AddGtk(gtk => gtk
            .OnMauiApplicationCreated(_ => IPlatformApplication.Current?.HandleMauiEvents())
            .OnApplicationShutdown(_ =>
            {
                IPlatformApplication.Current?.HandleMauiEvents(bind: false);
                SentryMauiEventProcessor.InForeground = false;
            })));
        return options;
    }
}
