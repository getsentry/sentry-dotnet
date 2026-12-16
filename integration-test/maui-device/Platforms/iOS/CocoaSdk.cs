using System.Runtime.InteropServices;
using ObjCRuntime;

namespace Sentry.Maui.Device.IntegrationTestApp;

internal static class CocoaSdk
{
    public static void Flush(TimeSpan timeout) =>
        Flush(Class.GetHandle("SentryObjCSDK"), Selector.GetHandle("flush:"), timeout.TotalSeconds);

    // Sentry.Bindings.Cocoa doesn't bind +[SentryObjCSDK flush:]
    [DllImport(Constants.ObjectiveCLibrary, EntryPoint = "objc_msgSend")]
    private static extern void Flush(IntPtr receiver, IntPtr selector, double timeout);
}
