using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Maui.LifecycleEvents;
using Sentry;
using Sentry.Extensibility;
using Sentry.Extensions.Logging;
using Sentry.Extensions.Logging.Extensions.DependencyInjection;
using Sentry.Maui;
using Sentry.Maui.Internal;

// ReSharper disable once CheckNamespace
namespace Microsoft.Maui.Hosting;

/// <summary>
/// Sentry extensions for <see cref="MauiAppBuilder"/>.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class SentryMauiAppBuilderExtensions
{
    /// <summary>
    /// Uses Sentry integration.
    /// </summary>
    /// <param name="builder">The builder.</param>
    /// <returns>The <paramref name="builder"/>.</returns>
    public static MauiAppBuilder UseSentry(this MauiAppBuilder builder)
        => UseSentry(builder, (Action<SentryMauiOptions>?)null);

    /// <summary>
    /// Uses Sentry integration.
    /// </summary>
    /// <param name="builder">The builder.</param>
    /// <param name="dsn">The DSN.</param>
    /// <returns>The <paramref name="builder"/>.</returns>
    public static MauiAppBuilder UseSentry(this MauiAppBuilder builder, string dsn)
        => builder.UseSentry(o => o.Dsn = dsn);

    /// <summary>
    /// Uses Sentry integration.
    /// </summary>
    /// <param name="builder">The builder.</param>
    /// <param name="configureOptions">An action to configure the options.</param>
    /// <returns>The <paramref name="builder"/>.</returns>
    public static MauiAppBuilder UseSentry(this MauiAppBuilder builder,
        Action<SentryMauiOptions>? configureOptions)
    {
        var services = builder.Services;

        services.AddSingleton<IConfigureOptions<SentryMauiOptions>, SentryMauiConfigurationOptionsSetup>();
        if (configureOptions != null)
        {
            services.Configure(configureOptions);
        }

        services.AddLogging();
        HostLoggerProviders.Add(
            services,
            events: c => new SentryMauiLoggerProvider(
                c.GetRequiredService<IOptions<SentryMauiOptions>>(), c.GetRequiredService<IHub>()),
            structuredLogs: c => new SentryMauiStructuredLoggerProvider(c.GetRequiredService<IHub>()));
        services.TryAddSingleton<HostIntegrationMarker>();
        services.AddSingleton<IMauiInitializeService, SentryMauiInitializer>();
        services.AddSingleton<IConfigureOptions<SentryMauiOptions>, SentryMauiOptionsSetup>();
        services.AddSingleton<Disposer>();

        // Add a delegate rule in order to ignore Configuration like "appsettings.json" and "appsettings.{HostEnvironment}.json"
        builder.Logging.AddFilter<SentryMauiLoggerProvider>(_ => true);
        // Add non-delegate rules in order to respect Configuration like "appsettings.json" and "appsettings.{HostEnvironment}.json"
        builder.Logging.AddFilter<SentryMauiStructuredLoggerProvider>("Sentry.ISentryClient", LogLevel.None);

        // Add default event binders
        services.AddSingleton<IMauiElementEventBinder, MauiButtonEventsBinder>();
        services.AddSingleton<IMauiElementEventBinder, MauiImageButtonEventsBinder>();
        services.AddSingleton<IMauiElementEventBinder, MauiGestureRecognizerEventsBinder>();
        services.AddSingleton<IMauiElementEventBinder, MauiSessionReplayMaskControlsOfTypeBinder>();

        // Resolve options configured via the options callback and register any binders injected by integrations
        var options = new SentryMauiOptions();
        configureOptions?.Invoke(options);
        foreach (var eventBinder in options.IntegrationEventBinders)
        {
            eventBinder.Register(services);
        }
        foreach (var configureLifecycleEvents in options.IntegrationLifecycleEvents)
        {
            builder.ConfigureLifecycleEvents(configureLifecycleEvents);
        }

        // This is ultimately the class that enables all the MauiElementEventBinders above
        services.TryAddSingleton<IMauiEventsBinder, MauiEventsBinder>();

        services.AddSentry<SentryMauiOptions>(initializeSdk: false);

        builder.RegisterMauiEventsBinder();

        return builder;
    }

    private static void RegisterMauiEventsBinder(this MauiAppBuilder builder)
    {
        // Bind to MAUI events during the platform-specific application creating events.
        // Note that we used to do this in SentryMauiInitializer, but that approach caused the
        // IApplication instance to be constructed earlier than normal, having the side-effect
        // of interfering with a common approach to static DI in App.xaml.cs or AppShell.xaml.cs.
        // See https://github.com/getsentry/sentry-dotnet/issues/2001

        builder.ConfigureLifecycleEvents(events =>
        {
#if __IOS__
            events.AddiOS(lifecycle =>
            {
                lifecycle.FinishedLaunching((application, launchOptions) =>
                {
                    // A bit of hackery here, because we can't mock UIKit.UIApplication in tests.
                    var platformApplication = application != null!
                        ? application.Delegate as IPlatformApplication
                        : launchOptions["application"] as IPlatformApplication;

                    platformApplication?.HandleMauiEvents();
                    return true;
                });
                lifecycle.WillTerminate(application =>
                {
                    if (application == null!)
                    {
                        return;
                    }

                    var platformApplication = application.Delegate as IPlatformApplication;
                    platformApplication?.HandleMauiEvents(bind: false);

                    //According to https://developer.apple.com/documentation/uikit/uiapplicationdelegate/1623111-applicationwillterminate#discussion
                    //WillTerminate is called: in situations where the app is running in the background (not suspended) and the system needs to terminate it for some reason.
                    SentryMauiEventProcessor.InForeground = false;
                });

                // Apps using the UIScene lifecycle (required by Xcode 27) get the Scene* events instead
                lifecycle.OnActivated(application => SentryMauiEventProcessor.InForeground = true);
                lifecycle.SceneOnActivated(scene => SentryMauiEventProcessor.InForeground = true);

                lifecycle.DidEnterBackground(application => SentryMauiEventProcessor.InForeground = false);
                lifecycle.SceneDidEnterBackground(scene => SentryMauiEventProcessor.InForeground = AnyOtherSceneIsActive(scene));
                lifecycle.OnResignActivation(application => SentryMauiEventProcessor.InForeground = false);
                lifecycle.SceneOnResignActivation(scene => SentryMauiEventProcessor.InForeground = AnyOtherSceneIsActive(scene));

                static bool AnyOtherSceneIsActive(UIKit.UIScene scene) =>
                    UIKit.UIApplication.SharedApplication.ConnectedScenes.ToArray()
                        .Any(s => s != scene && s.ActivationState == UIKit.UISceneActivationState.ForegroundActive);
            });
#elif ANDROID
            events.AddAndroid(lifecycle =>
            {
                lifecycle.OnApplicationCreating(application => (application as IPlatformApplication)?.HandleMauiEvents());
                lifecycle.OnDestroy(application => (application as IPlatformApplication)?.HandleMauiEvents(bind: false));

                lifecycle.OnResume(activity => SentryMauiEventProcessor.InForeground = true);
                lifecycle.OnStart(activity => SentryMauiEventProcessor.InForeground = true);

                lifecycle.OnStop(activity => SentryMauiEventProcessor.InForeground = false);
                lifecycle.OnPause(activity => SentryMauiEventProcessor.InForeground = false);
            });
#elif WINDOWS
            events.AddWindows(lifecycle =>
            {
                lifecycle.OnLaunching((application, _) => (application as IPlatformApplication)?.HandleMauiEvents());
                lifecycle.OnClosed((application, _) => (application as IPlatformApplication)?.HandleMauiEvents(bind: false));
            });
#endif
        });
    }

    internal static void HandleMauiEvents(this IPlatformApplication platformApplication, bool bind = true)
    {
        // We need to resolve the application manually, because it's not necessarily
        // set on platformApplication.Application at this point in the lifecycle.
        var services = platformApplication.Services;
        var app = services.GetService<IApplication>();

        // Use a real Application control, because the required events needed for binding
        // are not present on IApplication and related interfaces.
        if (app is not Application application)
        {
            var options = services.GetService<IOptions<SentryMauiOptions>>()?.Value;
            options?.LogWarning("Could not bind to MAUI events!");
            return;
        }

        // Bind the events
        var binder = services.GetRequiredService<IMauiEventsBinder>();
        binder.HandleApplicationEvents(application, bind);
    }
}
