using Android.Content.PM;
using Android.OS;
using Sentry.Android;
using Sentry.Android.Callbacks;
using Sentry.Android.Extensions;
using Sentry.Extensibility;
using Sentry.JavaSdk;
using Sentry.JavaSdk.Android.Core;
using Sentry.JavaSdk.Android.Core.Internal.Util;

// Don't let the Sentry Android SDK auto-init, as we do that manually in SentrySdk.Init
// See https://docs.sentry.io/platforms/android/configuration/manual-init/
// This attribute automatically adds the metadata to the final AndroidManifest.xml
[assembly: MetaData("io.sentry.auto-init", Value = "false")]

// Set the hybrid SDK name
[assembly: MetaData("io.sentry.sdk.name", Value = "sentry.java.android.dotnet")]

// ReSharper disable once CheckNamespace
namespace Sentry;

public static partial class SentrySdk
{
    private static AndroidContext AppContext { get; set; } = Application.Context;

    private static void InitSentryAndroidSdk(SentryOptions options)
    {
        var defaults = options.ScopeDefaults;

        // Make sure we capture managed exceptions from the Android environment
        AndroidEnvironment.UnhandledExceptionRaiser += AndroidEnvironment_UnhandledExceptionRaiser;

        // Define the configuration for the Android SDK
        SentryAndroidOptions? nativeOptions = null;

        var configuration = new OptionsConfigurationCallback(o =>
        {
            // Capture the android options reference on the outer scope
            nativeOptions = o;

            // TODO: Should we set the DistinctId to match the one used by GlobalSessionManager?
            //o.DistinctId = ?

            // These options are copied over from our SentryOptions
            o.AttachStacktrace = options.AttachStacktrace;
            o.Debug = options.Debug;
            o.DiagnosticLevel = options.DiagnosticLevel.ToJavaSentryLevel();
            o.Dist = defaults.Distribution;
            o.Dsn = options.Dsn;
            // Hardcode to false because .NET SDK manages sessions itself
            o.EnableAutoSessionTracking = false;
            o.Environment = defaults.Environment;
            o.MaxAttachmentSize = options.MaxAttachmentSize;
            o.MaxBreadcrumbs = options.MaxBreadcrumbs;
            o.MaxCacheItems = options.MaxCacheItems;
            o.MaxQueueSize = options.MaxQueueItems;
            o.Release = defaults.Release;
            o.SampleRate = options.SampleRate.HasValue ? (JavaDouble)Convert.ToDouble(options.SampleRate.Value) : null;
            o.SendClientReports = options.SendClientReports;
            ApplyDataCollection(options, o);
            o.ServerName = options.ServerName;
            o.SessionTrackingIntervalMillis = (long)options.AutoSessionTrackingInterval.TotalMilliseconds;
            o.ShutdownTimeoutMillis = (long)options.ShutdownTimeout.TotalMilliseconds;

            var signalHandlerStrategy = options.Native.ExperimentalOptions.SignalHandlerStrategy;
            if (signalHandlerStrategy == SignalHandlerStrategy.ChainAtStart
                && Type.GetType("Mono.RuntimeStructs") == null)
            {
                options.LogInfo(
                    "Using SignalHandlerStrategy.Default on .NET CoreCLR. " +
                    "SignalHandlerStrategy.ChainAtStart is only required on the Mono runtime.");
                signalHandlerStrategy = SignalHandlerStrategy.Default;
            }
            if (signalHandlerStrategy == SignalHandlerStrategy.ChainAtStart
                && System.Environment.Version is { Major: 10, Minor: 0, Build: < 4 })
            {
                options.LogWarning(
                    "SignalHandlerStrategy.ChainAtStart is not compatible with .NET runtime {0}. " +
                    "Falling back to SignalHandlerStrategy.Default. Update to .NET runtime 10.0.4 or later.",
                    System.Environment.Version);
                signalHandlerStrategy = SignalHandlerStrategy.Default;
            }
            o.SetNativeHandlerStrategy(signalHandlerStrategy switch
            {
                SignalHandlerStrategy.ChainAtStart => NdkHandlerStrategy.SentryHandlerStrategyChainAtStart,
                _ => NdkHandlerStrategy.SentryHandlerStrategyDefault
            });

            if (options.CacheDirectoryPath is { } cacheDirectoryPath)
            {
                // Set a separate cache path for the Android SDK so we don't step on the managed one
                o.CacheDirPath = Path.Combine(cacheDirectoryPath, "android");
            }

            // NOTE: options.DefaultTags are forwarded to the scope observer in SentrySdk.InitHub so the
            //       Android SDK attaches them to native crashes. The Enricher continues to apply them to
            //       managed events at send time.

            if (options.HttpProxy is System.Net.WebProxy proxy)
            {
                var creds = proxy.Credentials as System.Net.NetworkCredential;
                o.SetProxy(new JavaSdk.SentryOptions.Proxy
                {
                    Host = proxy.Address?.Host,
                    Port = proxy.Address?.Port.ToString(CultureInfo.InvariantCulture),
                    User = creds?.UserName,
                    Pass = creds?.Password
                });
            }

            if (options.BeforeBreadcrumbInternal is { } beforeBreadcrumb)
            {
                o.BeforeBreadcrumb = new BeforeBreadcrumbCallback(beforeBreadcrumb, options);
            }

            // These options we have behind feature flags
            if (options is { IsPerformanceMonitoringEnabled: true, Native.EnableTracing: true })
            {
                o.TracesSampleRate = (JavaDouble?)options.TracesSampleRate;

                if (options.TracesSampler is { } tracesSampler)
                {
                    o.TracesSampler = new TracesSamplerCallback(tracesSampler, options);
                }
            }

            o.BeforeSend = CreateBeforeSendCallback(options, o);

            // These options are from SentryAndroidOptions
            o.AttachScreenshot = options.Native.AttachScreenshot;
            o.AnrEnabled = options.Native.AnrEnabled;
            o.AnrReportInDebug = options.Native.AnrReportInDebug;
            o.AnrTimeoutIntervalMillis = (long)options.Native.AnrTimeoutInterval.TotalMilliseconds;
            o.EnableActivityLifecycleBreadcrumbs = options.Native.EnableActivityLifecycleBreadcrumbs;
            o.EnableAutoActivityLifecycleTracing = options.Native.EnableAutoActivityLifecycleTracing;
            o.EnableActivityLifecycleTracingAutoFinish = options.Native.EnableActivityLifecycleTracingAutoFinish;
            o.EnableAppComponentBreadcrumbs = options.Native.EnableAppComponentBreadcrumbs;
            o.EnableAppLifecycleBreadcrumbs = options.Native.EnableAppLifecycleBreadcrumbs;
            o.EnableRootCheck = options.Native.EnableRootCheck;
            o.EnableSystemEventBreadcrumbs = options.Native.EnableSystemEventBreadcrumbs;
            o.EnableNetworkEventBreadcrumbs = options.Native.EnableNetworkEventBreadcrumbs;
            o.EnableUserInteractionBreadcrumbs = options.Native.EnableUserInteractionBreadcrumbs;
            o.EnableUserInteractionTracing = options.Native.EnableUserInteractionTracing;
            o.TombstoneEnabled = options.Native.TombstoneEnabled;
            o.ReportHistoricalTombstones = options.Native.ReportHistoricalTombstones;

            // These options are in Java.SentryOptions but not ours
            o.AttachThreads = options.Native.AttachThreads;
            o.ConnectionTimeoutMillis = (int)options.Native.ConnectionTimeout.TotalMilliseconds;
            o.EnableNdk = options.Native.EnableNdk;
            o.EnableScopePersistence = options.Native.EnableScopePersistence;
            o.EnableShutdownHook = options.Native.EnableShutdownHook;
            o.EnableUncaughtExceptionHandler = options.Native.EnableUncaughtExceptionHandler;
            if (options.Native.FlushTimeout is { } flushTimeout)
            {
                o.FlushTimeoutMillis = (long)flushTimeout.TotalMilliseconds;
            }
            o.ProfilesSampleRate = (JavaDouble?)options.Native.ProfilesSampleRate;
            o.PrintUncaughtStackTrace = options.Native.PrintUncaughtStackTrace;
            o.ReadTimeoutMillis = (int)options.Native.ReadTimeout.TotalMilliseconds;

            // In-App Excludes and Includes to be passed to the Android SDK
            options.Native.InAppExcludes?.ForEach(o.AddInAppExclude);
            options.Native.InAppIncludes?.ForEach(o.AddInAppInclude);

            o.SessionReplay.OnErrorSampleRate =
                (JavaDouble?)options.Native.ExperimentalOptions.SessionReplay.OnErrorSampleRate;
            o.SessionReplay.SessionSampleRate =
                (JavaDouble?)options.Native.ExperimentalOptions.SessionReplay.SessionSampleRate;
            o.SessionReplay.SetMaskAllImages(options.Native.ExperimentalOptions.SessionReplay.MaskAllImages);
            o.SessionReplay.SetMaskAllText(options.Native.ExperimentalOptions.SessionReplay.MaskAllText);
            if (o.ReplayController is { } replayController)
            {
                replayController.BreadcrumbConverter = new DotnetReplayBreadcrumbConverter(o);
            }

            // These options are intentionally set and not exposed for modification
            o.EnableExternalConfiguration = false;
            o.EnableDeduplication = false;
            o.AttachServerName = false;
            o.NativeSdkName = "sentry.native.android.dotnet";

            // These options are intentionally not expose or modified
            //o.MaxRequestBodySize   // N/A for Android apps
            //o.MaxSpans             // See https://github.com/getsentry/sentry-dotnet/discussions/1698

            // Don't capture managed exceptions in the native SDK, since we already capture them in the managed SDK
            TryAddIgnoredExceptionForType(o, "android/runtime/JavaProxyThrowable");
            TryAddIgnoredExceptionForType(o, "net/dot/jni/internal/JavaProxyThrowable");

            // Deliver network and system event breadcrumbs in the main thread
            // See https://github.com/getsentry/sentry-dotnet/issues/3828
            var networkLogger = new AndroidDiagnosticLogger(options.DiagnosticLogger);
            var buildInfoProvider = new BuildInfoProvider(networkLogger);
            var mainHandler = new AndroidHandler(AndroidLooper.MainLooper!);
            o.ConnectionStatusProvider =
                new AndroidConnectionStatusProvider(AppContext, o, buildInfoProvider, o.MonotonicTicker!, mainHandler, executorService: null).JavaCast<IConnectionStatusProvider>();
            o.AddIntegration(new SystemEventsBreadcrumbsIntegration(AppContext, mainHandler).JavaCast<JavaSdk.IIntegration>());
        });

        // Now initialize the Android SDK (with a logger only if we're debugging)
        if (options.Debug && options.DiagnosticLogger is { } logger)
        {
            var androidLogger = new AndroidDiagnosticLogger(logger);
            SentryAndroid.Init(AppContext, androidLogger, configuration);
        }
        else
        {
            SentryAndroid.Init(AppContext, configuration);
        }

        // Set options for the managed SDK that depend on the Android SDK. (The user will not be able to modify these.)
        options.AddEventProcessor(new AndroidEventProcessor(nativeOptions!));
        options.DeviceLogAttributes = new(AndroidDeviceLogAttributes.Create);
        if (options.Android.LogCatIntegration != LogCatIntegrationType.None)
        {
            options.AddEventProcessor(new LogCatAttachmentEventProcessor(options.DiagnosticLogger, options.Android.LogCatIntegration, options.Android.LogCatMaxLines));
        }
        options.CrashedLastRun = () => JavaSdk.Sentry.IsCrashedLastRun()?.BooleanValue() is true;
        options.EnableScopeSync = true;
        options.ScopeObserver = new AndroidScopeObserver(options);
        // Don't capture Java Runtime exceptions in the managed SDK, since we already capture them in the native SDK
        options.AddExceptionFilterForType<Java.Lang.RuntimeException>();

        // TODO: Pause/Resume
    }

    internal static void ApplyDataCollection(SentryOptions options, JavaSdk.SentryOptions nativeOptions)
    {
#pragma warning disable CS0618
        nativeOptions.SendDefaultPii = options.SendDefaultPii;
#pragma warning restore CS0618
        options.DataCollection?.ApplyTo(nativeOptions.DataCollection);
    }

    internal static void TryAddIgnoredExceptionForType(JavaSdk.SentryOptions nativeOptions, string jniClassName)
    {
        if (Java.Interop.JniEnvironment.Types.TryFindClass(jniClassName, out var classRef) &&
            JavaObject.GetObject<JavaClass>(classRef.Handle, JniHandleOwnership.TransferLocalRef) is { } javaClass)
        {
            nativeOptions.AddIgnoredExceptionForType(javaClass);
        }
    }

    internal static JavaSdk.SentryOptions.IBeforeSendCallback? CreateBeforeSendCallback(
        SentryOptions options, JavaSdk.SentryOptions javaOptions)
    {
        JavaSdk.SentryOptions.IBeforeSendCallback? callback = null;
        if (options.Native.EnableBeforeSend && options.BeforeSendInternal is { } beforeSend)
        {
            callback = new BeforeSendCallback(BeforeSendWrapper(options, beforeSend), options, javaOptions);
        }

        return options.Android.SuppressSegfaults ? new SegfaultSuppressionCallback(callback) : callback;
    }

    private static Func<SentryEvent, SentryHint, SentryEvent?> BeforeSendWrapper(
        SentryOptions options, Func<SentryEvent, SentryHint, SentryEvent?> beforeSend)
    {
        return (evt, hint) =>
        {
            try
            {
                return beforeSend(evt, hint);
            }
            catch (Exception e)
            {
                // Dropping the event is left to the Java SDK, which also records the client report for it.
                options.LogError(e, "Android BeforeSend callback failed.");
                return null;
            }
        };
    }

    private static void AndroidEnvironment_UnhandledExceptionRaiser(object? _, RaiseThrowableEventArgs e)
    {
        var description = "This exception was caught by the Android global error handler.";
        if (!e.Handled)
        {
            description += " The application likely crashed as a result of this exception.";
            CurrentOptions?.StartupCrashMarker.WriteIfStartupCrash();
        }

        e.Exception.SetSentryMechanism("UnhandledExceptionRaiser", description, e.Handled);

        CaptureException(e.Exception);

        if (!e.Handled)
        {
            Close();
        }
    }

    internal static string? GetDefaultReleaseString()
    {
        var packageName = AppContext.PackageName;
        if (packageName == null)
        {
            return null;
        }

#pragma warning disable CS0618 // Type or member is obsolete
        var packageInfo = AppContext.PackageManager?.GetPackageInfo(packageName, PackageInfoFlags.Permissions);
#pragma warning restore CS0618 // Type or member is obsolete
        return packageInfo == null ? null : $"{packageName}@{packageInfo.VersionName}+{packageInfo.GetVersionCode()}";
    }

    internal static string? GetDefaultDistributionString() => GetAndroidPackageVersionCode()?.ToString();

    private static long? GetAndroidPackageVersionCode()
    {
        var packageName = AppContext.PackageName;
        if (packageName == null)
        {
            return null;
        }

#pragma warning disable CS0618 // Type or member is obsolete
        var packageInfo = AppContext.PackageManager?.GetPackageInfo(packageName, PackageInfoFlags.Permissions);
#pragma warning restore CS0618 // Type or member is obsolete
        return packageInfo?.GetVersionCode();
    }

    private static long? GetVersionCode(this PackageInfo packageInfo)
    {
        // The value comes from different property depending on Android version
        if (AndroidBuild.VERSION.SdkInt >= BuildVersionCodes.P)
        {
#pragma warning disable CA1416
            // callsite only reachable on Android >= P (28)
            return packageInfo.LongVersionCode;
#pragma warning restore CA1416
        }

#pragma warning disable CS0618
        // obsolete on Android >= P (28)
#pragma warning disable CA1422
        // 'PackageInfo.VersionCode' is obsoleted on: 'Android' 28.0 and later.
        return packageInfo.VersionCode;
#pragma warning restore CA1422
#pragma warning restore CS0618
    }
}
