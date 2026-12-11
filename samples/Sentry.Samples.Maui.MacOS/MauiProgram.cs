using Microsoft.Maui.Platforms.MacOS.Essentials;
using Microsoft.Maui.Platforms.MacOS.Hosting;

namespace Sentry.Samples.Maui.MacOS;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder
            .UseMauiAppMacOS<App>()
            // Sentry uses the Essentials screenshot service when AttachScreenshot is enabled
            .AddMacOSEssentials()
            .UseSentry(options =>
            {
#if !SENTRY_DSN_DEFINED_IN_ENV
                // A DSN is required. You can set here in code, or you can set it in the SENTRY_DSN environment variable.
                // See https://docs.sentry.io/product/sentry-basics/dsn-explainer/
                options.Dsn = SamplesShared.Dsn;
#endif
                options.Debug = true;
                options.TracesSampleRate = 1.0;

                // Breadcrumbs are created for MAUI events such as page navigation and button clicks
                options.IncludeTextInBreadcrumbs = true;
                options.IncludeTitleInBreadcrumbs = true;

                // Be aware that screenshots may contain PII
                options.AttachScreenshot = true;

                // On macOS, Sentry uses the native Cocoa SDK, so its options are available below
                // https://docs.sentry.io/platforms/apple/guides/macos/configuration/
                options.Native.EnableAppHangTracking = true;
            });

        return builder.Build();
    }
}
