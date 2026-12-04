using CoreFoundation;
using Foundation;
using Sentry.Cocoa;
using Sentry.Cocoa.Extensions;
using Sentry.Extensibility;
using Sentry.Internal;

// ReSharper disable once CheckNamespace
namespace Sentry;

public static partial class SentrySdk
{
    private static void InitSentryCocoaSdk(SentryOptions options)
    {
        options.LogDebug("Initializing native SDK");

        var defaults = options.ScopeDefaults;

        // Set options for the Cocoa SDK
        var nativeOptions = new SentryCocoaSdkOptions();

        // These options are copied over from our SentryOptions
        nativeOptions.AttachStacktrace = options.AttachStacktrace;
        nativeOptions.Debug = options.Debug;
        nativeOptions.DiagnosticLevel = options.DiagnosticLevel.ToCocoaSentryLevel();
        nativeOptions.Dsn = options.Dsn;
        // Hardcode to false because .NET SDK manages sessions itself
        nativeOptions.EnableAutoSessionTracking = false;
        nativeOptions.EnableCaptureFailedRequests = options.CaptureFailedRequests;
        nativeOptions.FailedRequestStatusCodes = GetFailedRequestStatusCodes(options.FailedRequestStatusCodes);
        nativeOptions.MaxAttachmentSize = (nuint)options.MaxAttachmentSize;
        nativeOptions.MaxBreadcrumbs = (nuint)options.MaxBreadcrumbs;
        nativeOptions.MaxCacheItems = (nuint)options.MaxCacheItems;
        nativeOptions.ReleaseName = defaults.Release;
        nativeOptions.SampleRate = options.SampleRate;
        nativeOptions.SendClientReports = options.SendClientReports;
        ApplyDataCollection(options, nativeOptions);
        nativeOptions.SessionTrackingIntervalMillis = (nuint)options.AutoSessionTrackingInterval.TotalMilliseconds;

        nativeOptions.Environment = defaults.Environment;

        // These options are not available in the Sentry Cocoa SDK
        // nativeOptions.? = options.InitCacheFlushTimeout;
        // nativeOptions.? = options.MaxQueueItems;
        // nativeOptions.? = options.ShutdownTimeout;

        // NOTE: options.CacheDirectoryPath - No option for this in Sentry Cocoa, but caching is still enabled
        // https://github.com/getsentry/sentry-cocoa/issues/1051

        // NOTE: options.DefaultTags are forwarded to the scope observer in SentrySdk.InitHub so the
        //       Cocoa SDK attaches them to native crashes. The Enricher continues to apply them to
        //       managed events at send time.

        if (options.BeforeBreadcrumbInternal is { } beforeBreadcrumb)
        {
            nativeOptions.BeforeBreadcrumb = b =>
            {
                // Note: The Cocoa SDK doesn't yet support hints.
                // See https://github.com/getsentry/sentry-cocoa/issues/2325
                var hint = new SentryHint();
                var breadcrumb = b.ToBreadcrumb(options.DiagnosticLogger);

                CocoaSdk.SentryObjCBreadcrumb? result;
                try
                {
                    result = beforeBreadcrumb(breadcrumb, hint)?.ToCocoaBreadcrumb();
                }
                catch (Exception ex)
                {
                    options.LogError(ex, "Cocoa BeforeBreadcrumb callback failed.");
                    result = null;
                }

                // bgen drops the nullability of Func<> return types, see https://github.com/getsentry/sentry-dotnet/issues/6050
                return result!;
            };
        }

        // These options we have behind feature flags
        if (options is { IsPerformanceMonitoringEnabled: true, Native.EnableTracing: true })
        {
            nativeOptions.TracesSampleRate = options.TracesSampleRate;

            if (options.TracesSampler is { } tracesSampler)
            {
                nativeOptions.TracesSampler = cocoaContext =>
                {
                    var context = cocoaContext.ToTransactionSamplingContext();
                    double? result;
                    try
                    {
                        result = tracesSampler(context);
                    }
                    catch (Exception ex)
                    {
                        options.LogError(ex, "TracesSampler callback failed.");
                        result = null;
                    }

                    // bgen drops the nullability of Func<> return types, see https://github.com/getsentry/sentry-dotnet/issues/6050
                    return result!;
                };
            }
        }

        // bgen drops the nullability of Func<> return types, see https://github.com/getsentry/sentry-dotnet/issues/6050
        nativeOptions.BeforeSend = evt => ProcessOnBeforeSend(options, evt)!;

        if (options.OnCrashedLastRun is { } onCrashedLastRun)
        {
            nativeOptions.OnCrashedLastRun = evt =>
            {
                // because we delegate to user code, we need to protect anything that could happen in this event
                try
                {
                    var sentryEvent = evt.ToSentryEvent();
                    if (sentryEvent != null)
                    {
                        onCrashedLastRun(sentryEvent);
                    }
                }
                catch (Exception ex)
                {
                    options.LogError(ex, "Crashed Last Run Error");
                }
            };
        }

        // These options are from Cocoa's SentryOptions
#if !MACOS
        // The Cocoa SDK has no UIKit based features (screenshots, UIViewController and user interaction tracing,
        // session replay) on macOS
        nativeOptions.AttachScreenshot = options.Native.AttachScreenshot;
        nativeOptions.EnableUIViewControllerTracing = options.Native.EnableUIViewControllerTracing;
        nativeOptions.EnableUserInteractionTracing = options.Native.EnableUserInteractionTracing;
        nativeOptions.IdleTimeout = options.Native.IdleTimeout.TotalSeconds;
#endif
        nativeOptions.AppHangTimeoutInterval = options.Native.AppHangTimeoutInterval.TotalSeconds;
        nativeOptions.Dist = defaults.Distribution;
        nativeOptions.EnableAppHangTracking = options.Native.EnableAppHangTracking;
        nativeOptions.EnableAutoBreadcrumbTracking = options.Native.EnableAutoBreadcrumbTracking;
        nativeOptions.EnableAutoPerformanceTracing = options.Native.EnableAutoPerformanceTracing;
        nativeOptions.EnableCoreDataTracing = options.Native.EnableCoreDataTracing;
        nativeOptions.EnableFileIOTracing = options.Native.EnableFileIOTracing;
        nativeOptions.EnableMemoryIntrospection = options.Native.EnableMemoryIntrospection;
        nativeOptions.EnableNetworkBreadcrumbs = options.Native.EnableNetworkBreadcrumbs;
        nativeOptions.EnableNetworkTracking = options.Native.EnableNetworkTracking;
#pragma warning disable CS0618 // Type or member is obsolete
        nativeOptions.EnableWatchdogTerminationTracking = options.Native.EnableWatchdogTerminationTracking;
#pragma warning restore CS0618 // Type or member is obsolete
        nativeOptions.EnableSwizzling = options.Native.EnableSwizzling;
        nativeOptions.UrlSessionDelegate = options.Native.UrlSessionDelegate;

        // StitchAsyncCode removed from Cocoa SDK in 8.6.0 with https://github.com/getsentry/sentry-cocoa/pull/2973
        // nativeOptions.StitchAsyncCode = options.Native.StitchAsyncCode;

        // In-App Includes to be passed to the Cocoa SDK
        options.Native.InAppIncludes?.ForEach(x => nativeOptions.AddInAppInclude(x));

        // These options are intentionally not expose or modified
        // nativeOptions.Enabled
        // nativeOptions.SdkInfo
        // nativeOptions.Integrations
        // nativeOptions.DefaultIntegrations
        // nativeOptions.EnableProfiling  (deprecated)

#if !MACOS
        // Session Replay options for the Cocoa SDK
        if (options.Native.ExperimentalOptions.SessionReplay.IsSessionReplayEnabled)
        {
            // For replay to work on iOS, session tracking must be enabled in the Cocoa SDK
            options.AutoSessionTracking = false;
            nativeOptions.EnableAutoSessionTracking = true;

            var sessionSampleRate = (float)(options.Native.ExperimentalOptions.SessionReplay.SessionSampleRate ?? 0f);
            var onErrorSampleRate = (float)(options.Native.ExperimentalOptions.SessionReplay.OnErrorSampleRate ?? 0f);
            var cocoaReplayOptions = new Sentry.CocoaSdk.SentryObjCReplayOptions();
            cocoaReplayOptions.SessionSampleRate = sessionSampleRate;
            cocoaReplayOptions.OnErrorSampleRate = onErrorSampleRate;
            cocoaReplayOptions.MaskAllText = options.Native.ExperimentalOptions.SessionReplay.MaskAllText;
            cocoaReplayOptions.MaskAllImages = options.Native.ExperimentalOptions.SessionReplay.MaskAllImages;
            cocoaReplayOptions.EnableViewRendererV2 = options.Native.ExperimentalOptions.SessionReplay.EnableViewRendererV2;
            cocoaReplayOptions.EnableFastViewRendering = options.Native.ExperimentalOptions.SessionReplay.EnableFastViewRendering;
            nativeOptions.SessionReplay = cocoaReplayOptions;
        }
#endif

        // Set hybrid SDK name
        SentryCocoaHybridSdk.Internal.Sdk.Name = "sentry.cocoa.dotnet";

        // Now initialize the Cocoa SDK
        SentryCocoaSdk.StartWithOptions(nativeOptions);

        // Set options for the managed SDK that depend on the Cocoa SDK. (The user will not be able to modify these.)
        options.AddEventProcessor(new CocoaEventProcessor());
        options.DeviceLogAttributes = CreateDeviceLogAttributes(options);
        if (!NSThread.IsMain)
        {
            // Cocoa finishes starting on the main queue, so rebuild once it has filled the native contexts
            DispatchQueue.MainQueue.DispatchAsync(() => options.DeviceLogAttributes = CreateDeviceLogAttributes(options));
        }
        options.CrashedLastRun = () => SentryCocoaSdk.CrashedLastRun;
        options.EnableScopeSync = true;
        options.ScopeObserver = new CocoaScopeObserver(options);

        // Note: don't use AddProfilingIntegration as it would print a warning if user used it too.
        if (!options.HasIntegration<ProfilingIntegration>())
        {
            options.AddIntegration(new ProfilingIntegration());
        }
        // TODO: Pause/Resume
    }

    private static Lazy<IReadOnlyList<KeyValuePair<string, string>>> CreateDeviceLogAttributes(SentryOptions options) =>
        new(() => CocoaDeviceLogAttributes.Create(options.DiagnosticLogger));

    // In sentry-cocoa 10, dataCollection.userInfo replaces sendDefaultPii and defaults to true, so always set it.
    internal static void ApplyDataCollection(SentryOptions options, SentryCocoaSdkOptions nativeOptions) =>
        nativeOptions.SendDefaultPii = options.DataCollectionResolver.UserInfo;

    internal static string GetDefaultReleaseString()
    {
        var packageName = GetBundleValue("CFBundleIdentifier");
        var packageVersion = GetBundleValue("CFBundleShortVersionString");
        var buildVersion = GetBundleValue("CFBundleVersion");

        return $"{packageName}@{packageVersion}+{buildVersion}";
    }

    internal static string GetDefaultDistributionString() => GetBundleValue("CFBundleVersion");

    private static string GetBundleValue(string key) =>
        NSBundle.MainBundle.ObjectForInfoDictionary(key)?.ToString() ?? string.Empty;

    private static CocoaSdk.SentryObjCHttpStatusCodeRange[] GetFailedRequestStatusCodes(IList<HttpStatusCodeRange> httpStatusCodeRanges)
    {
        var nativeRanges = new CocoaSdk.SentryObjCHttpStatusCodeRange[httpStatusCodeRanges.Count];
        for (var i = 0; i < httpStatusCodeRanges.Count; i++)
        {
            var range = httpStatusCodeRanges[i];
            nativeRanges[i] = new CocoaSdk.SentryObjCHttpStatusCodeRange(range.Start, range.End);
        }

        return nativeRanges;
    }

    [DebuggerStepThrough]
    internal static CocoaSdk.SentryObjCEvent? ProcessOnBeforeSend(SentryOptions options, CocoaSdk.SentryObjCEvent evt)
        => ProcessOnBeforeSend(options, evt, CurrentHub);

    /// <summary>
    /// Apply suppression logic for redundant native `SIGABRT` and `EXC_BAD_ACCESS` crash events
    /// that have already been captured as managed exceptions by the Sentry.NET SDK to avoid sending
    /// duplicate events to Sentry - once managed and once native.
    ///
    /// The managed exception is what a .NET developer would expect, and it is sent by the Sentry.NET SDK
    /// But we also get a native SIGABRT since it crashed the application, which is sent by the Sentry Cocoa SDK.
    /// </summary>
    private static bool SuppressNativeCrash(SentryOptions options, CocoaSdk.SentryObjCEvent evt)
    {
        // There should only be one exception on the event in this case
        if ((options.Native.SuppressSignalAborts || options.Native.SuppressExcBadAccess) && evt.Exceptions?.Length == 1)
        {
            // It will match the following characteristics
            var ex = evt.Exceptions[0];

            // Thankfully, sometimes we can see Xamarin's unhandled exception handler on the stack trace, so we can filter
            // them out. Here is the function that calls abort(), which we will use as a filter:
            // https://github.com/xamarin/xamarin-macios/blob/c55fbdfef95028ba03d0f7a35aebca03bd76f852/runtime/runtime.m#L1114-L1122
            if (options.Native.SuppressSignalAborts && ex.Type == "SIGABRT" && ex.Value == "Signal 6, Code 0" &&
                ex.Stacktrace?.Frames.Any(f => f.Function == "xamarin_unhandled_exception_handler") is true)
            {
                // Don't send it
                options.LogDebug("Discarded {0} error ({1}). Captured as  managed exception instead.", ex.Type,
                    ex.Value);
                return true;
            }

            // Similar workaround for NullReferenceExceptions. We don't have any easy way to know whether the
            // exception is managed code (compiled to native) or original native code though.
            // See: https://github.com/getsentry/sentry-dotnet/issues/3776
            if (options.Native.SuppressExcBadAccess && ex.Type == "EXC_BAD_ACCESS")
            {
                // Don't send it
                options.LogDebug("Discarded {0} error ({1}). Captured as  managed exception instead.", ex.Type,
                    ex.Value);
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// This overload allows us to inject an IHub for testing. During normal execution, the CurrentHub is used.
    /// However, since this class is static, there's no easy alternative way to inject this when executing tests.
    /// </summary>
    internal static CocoaSdk.SentryObjCEvent? ProcessOnBeforeSend(SentryOptions options, CocoaSdk.SentryObjCEvent evt, IHub hub)
    {
        // Redundant native crash events must be suppressed even if the SDK is
        // disabled (or not yet fully initialized) to avoid sending duplicates.
        // https://github.com/getsentry/sentry-dotnet/pull/4521#discussion_r2347616896
        if (SuppressNativeCrash(options, evt))
        {
            return null!;
        }

        // If the SDK is disabled, there are no event processors or before send to run.
        if (hub is DisabledHub)
        {
            return evt;
        }

        // We run our SIGABRT checks first before running managed processors.
        // Because we delegate to user code, we need to catch/log exceptions.
        try
        {
            // Normally the event processors would be invoked by the SentryClient, but the Cocoa SDK has its own client,
            // so we need to manually invoke any managed event processors here to apply them to Native events.
            var manualProcessors = GetEventProcessors(hub)
                .Where(p => p is not ISdkProcessor)
                .ToArray();
            if (manualProcessors.Length == 0 && options.BeforeSendInternal is null)
            {
                return evt;
            }

            // sentry-cocoa records its own before_send discard when we return null
            var sentryEvent = evt.ToSentryEvent();
            if (SentryEventHelper.ProcessEvent(sentryEvent, manualProcessors, null, options, DataCategory.Error,
                    recordDiscards: false)
                is not { } processedEvent)
            {
                return null;
            }

            processedEvent = SentryEventHelper.DoBeforeSend(processedEvent, new SentryHint(), options, recordDiscards: false);
            if (processedEvent == null)
            {
                return null;
            }

            // we only support a subset of mutated data to be passed back to the native SDK at this time
            processedEvent.CopyToCocoaSentryEvent(evt);

            return evt;
        }
        catch (Exception ex)
        {
            options.LogError(ex, "Error running managed event processors for native event");
            return null;
        }

        static IEnumerable<ISentryEventProcessor> GetEventProcessors(IHub hub)
        {
            if (hub is Hub fullHub)
            {
                return fullHub.ScopeManager.GetCurrent().Key.GetAllEventProcessors();
            }
            IEnumerable<ISentryEventProcessor>? eventProcessors = null;
            hub.ConfigureScope(scope => eventProcessors = scope.GetAllEventProcessors());
            return eventProcessors ?? [];
        }
    }
}
