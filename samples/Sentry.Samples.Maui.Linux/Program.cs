using System.Runtime.Versioning;
using Microsoft.Maui.Platforms.Linux.Gtk4.Platform;

// The GTK4 platform only runs on Linux
[assembly: SupportedOSPlatform("linux")]

namespace Sentry.Samples.Maui.Linux;

public class Program : GtkMauiApplication
{
    protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();

    public static void Main(string[] args) => new Program().Run(args);
}
