using Microsoft.Maui.Platforms.Linux.Gtk4.Hosting;
using Sentry.Maui;

namespace Sentry.Samples.Maui.Linux;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder
            .UseMauiAppLinuxGtk4<App>()
            .UseSentry(options =>
            {
#if !SENTRY_DSN_DEFINED_IN_ENV
                // A DSN is required. You can set here in code, or you can set it in the SENTRY_DSN environment variable.
                // See https://docs.sentry.io/product/sentry-basics/dsn-explainer/
                options.Dsn = SamplesShared.Dsn;
#endif
                // Hooks into the GTK4 platform's lifecycle. Requires the Sentry.Maui.Linux package.
                options.AddLinuxGtkIntegration();

                options.Debug = true;
                options.TracesSampleRate = 1.0;

                // Breadcrumbs are created for MAUI events such as page navigation and button clicks
                options.IncludeTextInBreadcrumbs = true;
                options.IncludeTitleInBreadcrumbs = true;
            });

        return builder.Build();
    }
}
