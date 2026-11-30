#if PLATFORM_NEUTRAL
using Microsoft.Maui.LifecycleEvents;

namespace Sentry.Maui.Internal;

/// <summary>
/// Hooks into the lifecycle of the GTK4 platform for Linux from maui-labs (Microsoft.Maui.Platforms.Linux.Gtk4).
/// </summary>
internal static class GtkLifecycleEvents
{
    public static void AddGtk(this ILifecycleBuilder events)
    {
        events.AddLateBoundEvent(
            Type.GetType("Microsoft.Maui.LifecycleEvents.GtkMauiApplicationCreated, Microsoft.Maui.Platforms.Linux.Gtk4"),
            typeof(GtkLifecycleEvents), nameof(MauiApplicationCreated));
        events.AddLateBoundEvent(
            Type.GetType("Microsoft.Maui.LifecycleEvents.GtkApplicationShutdown, Microsoft.Maui.Platforms.Linux.Gtk4"),
            typeof(GtkLifecycleEvents), nameof(ApplicationShutdown));
    }

    private static void MauiApplicationCreated(IApplication application) =>
        IPlatformApplication.Current?.HandleMauiEvents();

    // The parameter is a Gio.Application, which we can't reference
    private static void ApplicationShutdown(object application)
    {
        IPlatformApplication.Current?.HandleMauiEvents(bind: false);
        SentryMauiEventProcessor.InForeground = false;
    }
}
#endif
