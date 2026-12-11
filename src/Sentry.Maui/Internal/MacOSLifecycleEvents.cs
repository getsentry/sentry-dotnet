#if MACOS
using Foundation;
using Microsoft.Maui.LifecycleEvents;

namespace Sentry.Maui.Internal;

/// <summary>
/// Hooks into the lifecycle of the AppKit platform from maui-labs (Microsoft.Maui.Platforms.MacOS).
/// </summary>
internal static class MacOSLifecycleEvents
{
    public static void AddMacOS(this ILifecycleBuilder events)
    {
        events.AddLateBoundEvent(
            Type.GetType("Microsoft.Maui.LifecycleEvents.MacOSLifecycle+DidFinishLaunching, Microsoft.Maui.Platforms.MacOS"),
            typeof(MacOSLifecycleEvents), nameof(DidFinishLaunching));
        events.AddLateBoundEvent(
            Type.GetType("Microsoft.Maui.LifecycleEvents.MacOSLifecycle+WillTerminate, Microsoft.Maui.Platforms.MacOS"),
            typeof(MacOSLifecycleEvents), nameof(WillTerminate));
        events.AddLateBoundEvent(
            Type.GetType("Microsoft.Maui.LifecycleEvents.MacOSLifecycle+DidBecomeActive, Microsoft.Maui.Platforms.MacOS"),
            typeof(MacOSLifecycleEvents), nameof(DidBecomeActive));
        events.AddLateBoundEvent(
            Type.GetType("Microsoft.Maui.LifecycleEvents.MacOSLifecycle+DidResignActive, Microsoft.Maui.Platforms.MacOS"),
            typeof(MacOSLifecycleEvents), nameof(DidResignActive));
    }

    private static void DidFinishLaunching(NSNotification notification) =>
        IPlatformApplication.Current?.HandleMauiEvents();

    private static void WillTerminate(NSNotification notification)
    {
        IPlatformApplication.Current?.HandleMauiEvents(bind: false);
        SentryMauiEventProcessor.InForeground = false;
    }

    private static void DidBecomeActive(NSNotification notification) => SentryMauiEventProcessor.InForeground = true;

    private static void DidResignActive(NSNotification notification) => SentryMauiEventProcessor.InForeground = false;
}
#endif
