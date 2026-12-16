using Microsoft.Extensions.Logging;
using Sentry.Maui;

namespace Sentry.Maui.Device.IntegrationTestApp;

public static class MauiProgram
{
    // Slow CI runners can need more than the SDK's default 2 seconds to send an event before the app exits
    internal static readonly TimeSpan FlushTimeout = TimeSpan.FromSeconds(30);

    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder
            .UseMauiApp<App>()
            .UseSentry(options =>
            {
#if ANDROID
                options.Dsn = "{{SENTRY_DSN}}";
                options.Native.ExperimentalOptions.SignalHandlerStrategy = Sentry.Android.SignalHandlerStrategy.ChainAtStart;
#elif IOS
                options.FlushTimeout = FlushTimeout;
                options.ShutdownTimeout = FlushTimeout;
#endif
                options.Debug = false;
                options.DiagnosticLevel = SentryLevel.Error;
                // predictable crash envelopes only
                options.SendClientReports = false;
                options.AutoSessionTracking = false;

                options.SetBeforeBreadcrumb((breadcrumb, hint) =>
                {
                    App.ReceiveSystemBreadcrumb(breadcrumb);
                    return breadcrumb;
                });
            })
            .ConfigureFonts(fonts =>
            {
                fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
                fonts.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
            });

#if DEBUG
        builder.Logging.AddDebug();
#endif

        return builder.Build();
    }
}
