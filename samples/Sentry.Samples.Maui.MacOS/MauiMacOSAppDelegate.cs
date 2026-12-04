using Foundation;
using Microsoft.Maui.Platforms.MacOS.Platform;

namespace Sentry.Samples.Maui.MacOS;

[Register("MauiMacOSAppDelegate")]
public class MauiMacOSAppDelegate : MacOSMauiApplication
{
    protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
}
