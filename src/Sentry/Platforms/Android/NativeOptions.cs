using Sentry.Android;

// ReSharper disable once CheckNamespace
namespace Sentry;

public partial class SentryOptions
{
    /// <summary>
    /// Exposes additional options for the Android platform.
    /// </summary>
    public NativeOptions Native { get; }

    /// <summary>
    /// Provides additional options for the Android platform.
    /// </summary>
    public class NativeOptions
    {
        private readonly SentryOptions _options;

        internal NativeOptions(SentryOptions options)
        {
            _options = options;
        }

        // ---------- From SentryAndroidOptions.java ----------

        /// <summary>
        /// Gets or sets a value that indicates if ANR (Application Not Responding) is enabled.
        /// The default value is <c>true</c> (enabled).
        /// </summary>
        /// <remarks>
        /// See https://docs.sentry.io/platforms/android/configuration/app-not-respond/
        /// </remarks>
        public bool AnrEnabled { get; set; } = true;

        /// <summary>
        /// Gets or sets a value that indicates if ANR (Application Not Responding) is enabled on Debug mode.
        /// The default value is <c>false</c> (disabled).
        /// </summary>
        /// <remarks>
        /// See https://docs.sentry.io/platforms/android/configuration/app-not-respond/
        /// </remarks>
        public bool AnrReportInDebug { get; set; } = false;

        /// <summary>
        /// Gets or sets the ANR (Application Not Responding) timeout interval.
        /// The default values is 5 seconds.
        /// </summary>
        /// <remarks>
        /// See https://docs.sentry.io/platforms/android/configuration/app-not-respond/
        /// </remarks>
        public TimeSpan AnrTimeoutInterval { get; set; } = TimeSpan.FromSeconds(5);

        // TODO: Make this option work for .NET managed code
        /// <summary>
        /// Gets or sets a value that indicates whether to attach a screenshot when an error occurs.
        /// The default value is <c>false</c> (disabled).
        /// </summary>
        /// <remarks>
        /// This feature is provided by the Sentry Android SDK and thus only works for Java-based errors.
        /// See https://docs.sentry.io/platforms/android/enriching-events/screenshots/
        /// </remarks>
        public bool AttachScreenshot { get; set; } = false;

        /// <summary>
        /// Gets or sets a value that indicates if automatic breadcrumbs for <c>Activity</c> lifecycle events are
        /// enabled. The default value is <c>true</c> (enabled).
        /// </summary>
        /// <remarks>
        /// See https://docs.sentry.io/platforms/android/enriching-events/breadcrumbs/
        /// </remarks>
        public bool EnableActivityLifecycleBreadcrumbs { get; set; } = true;

        /// <summary>
        /// Gets or sets a value that indicates if automatic breadcrumbs for <c>App</c> components are enabled.
        /// The default value is <c>true</c> (enabled).
        /// </summary>
        /// <remarks>
        /// See https://docs.sentry.io/platforms/android/enriching-events/breadcrumbs/
        /// </remarks>
        public bool EnableAppComponentBreadcrumbs { get; set; } = true;

        /// <summary>
        /// Gets or sets a value that indicates if automatic breadcrumbs for <c>App</c> lifecycle events are enabled.
        /// The default value is <c>true</c> (enabled).
        /// </summary>
        /// <remarks>
        /// See https://docs.sentry.io/platforms/android/enriching-events/breadcrumbs/
        /// </remarks>
        public bool EnableAppLifecycleBreadcrumbs { get; set; } = true;

        /// <summary>
        /// Gets or sets a value that controls checking whether the device has been rooted.  The check itself may cause app stores to flag
        /// an application as harmful, in which case this property can be set <c>false</c> to disable the check.
        /// The default value is <c>true</c> (enabled).
        /// </summary>
        public bool EnableRootCheck { get; set; } = true;

        /// <summary>
        /// Gets or sets a value that indicates if automatic breadcrumbs for network events are enabled.
        /// The default value is <c>true</c> (enabled).
        /// </summary>
        /// <remarks>
        /// See https://docs.sentry.io/platforms/android/enriching-events/breadcrumbs/
        /// </remarks>
        public bool EnableNetworkEventBreadcrumbs { get; set; } = true;

        /// <summary>
        /// Gets or sets a value that indicates if automatic breadcrumbs for system events are enabled.
        /// The default value is <c>true</c> (enabled).
        /// </summary>
        /// <remarks>
        /// See https://docs.sentry.io/platforms/android/enriching-events/breadcrumbs/
        /// </remarks>
        public bool EnableSystemEventBreadcrumbs { get; set; } = true;

        /// <summary>
        /// Gets or sets a value that indicates if automatic breadcrumbs for user interactions are enabled.
        /// The default value is <c>true</c> (enabled).
        /// </summary>
        /// <remarks>
        /// See https://docs.sentry.io/platforms/android/enriching-events/breadcrumbs/
        /// </remarks>
        public bool EnableUserInteractionBreadcrumbs { get; set; } = true;

        /// <summary>
        /// Gets or sets a value that indicates if automatic instrumentation for <c>Activity</c> lifecycle tracing
        /// is enabled. The default value is <c>true</c> (enabled).
        /// Enabling this option also requires setting <see cref="SentryOptions.TracesSampleRate"/> or
        /// <see cref="SentryOptions.TracesSampler"/>. You can also control whether these transactions will
        /// finish automatically with <see cref="EnableActivityLifecycleTracingAutoFinish"/>.
        /// </summary>
        /// <remarks>
        /// See https://docs.sentry.io/platforms/android/performance/instrumentation/automatic-instrumentation/#androids-activity-instrumentation
        /// </remarks>
        public bool EnableAutoActivityLifecycleTracing { get; set; } = true;

        /// <summary>
        /// Gets or sets a value that indicates if automatic instrumentation for <c>Activity</c> lifecycle tracing
        /// should finish automatically. Requires <see cref="EnableAutoActivityLifecycleTracing"/> set <c>true</c>.
        /// The default value is <c>true</c> (enabled).
        /// </summary>
        /// <remarks>
        /// See https://docs.sentry.io/platforms/android/performance/instrumentation/automatic-instrumentation/#androids-activity-instrumentation
        /// </remarks>
        public bool EnableActivityLifecycleTracingAutoFinish { get; set; } = true;

        /// <summary>
        /// Gets or sets a value that indicates if automatic instrumentation for user interaction tracing is enabled.
        /// The default value is <c>false</c> (disabled).
        /// </summary>
        /// <remarks>
        /// See https://docs.sentry.io/platforms/android/performance/instrumentation/automatic-instrumentation/#user-interaction-instrumentation
        /// </remarks>
        public bool EnableUserInteractionTracing { get; set; } = false;

        /// <summary>
        /// Gets or sets a value that indicates if native crash reporting via tombstones is enabled.
        /// The default value is <c>false</c> (disabled).
        /// </summary>
        /// <remarks>
        /// See https://docs.sentry.io/platforms/android/configuration/tombstones/
        /// </remarks>
        public bool TombstoneEnabled { get; set; } = false;

        /// <summary>
        /// Gets or sets a value that indicates if historical tombstones should be reported.
        /// Requires <see cref="TombstoneEnabled"/> set <c>true</c>.
        /// The default value is <c>false</c> (disabled).
        /// </summary>
        /// <remarks>
        /// See https://docs.sentry.io/platforms/android/configuration/tombstones/
        /// </remarks>
        public bool ReportHistoricalTombstones { get; set; } = false;

        // ---------- From SentryOptions.java ----------

        /// <summary>
        /// Gets or sets a value that indicates if all the threads are automatically attached to all logged events.
        /// The default value is <c>false</c> (disabled).
        /// </summary>
        public bool AttachThreads { get; set; } = false;

        /// <summary>
        /// Gets or sets the connection timeout on the HTTP connection used by Java when sending data to Sentry.
        /// The default value is 5 seconds.
        /// </summary>
        public TimeSpan ConnectionTimeout { get; set; } = TimeSpan.FromSeconds(5);

        /// <summary>
        /// Gets or sets a value that indicates if the NDK (Android Native Development Kit) is enabled.
        /// The default value is <c>true</c> (enabled).
        /// </summary>
        /// <remarks>
        /// See https://docs.sentry.io/platforms/android/using-ndk/#disable-ndk-integration
        /// </remarks>
        public bool EnableNdk { get; set; } = true;

        /// <summary>
        /// Gets or sets a value that indicates if the Android SDK persists the current scope to disk, so that it
        /// can be attached to ANR and tombstone events reported on the next app launch.
        /// The default value is <c>true</c> (enabled).
        /// </summary>
        /// <remarks>
        /// The scope (user, tags, extras, contexts, breadcrumbs, …) is written to the app's cache directory on
        /// every change. Disable this to stop the Android SDK writing scope data to disk, at the cost of less
        /// context on ANR and tombstone events. With <c>OnErrorSampleRate</c>, a crash also loses its Session
        /// Replay, because the Android SDK sends that replay on the next app launch and finds it through the
        /// persisted scope.
        /// </remarks>
        public bool EnableScopePersistence { get; set; } = true;

        /// <summary>
        /// Gets or sets a value that indicates if the hook that flushes when the main Java thread shuts down
        /// is enabled. The default value is <c>true</c> (enabled).
        /// </summary>
        public bool EnableShutdownHook { get; set; } = true;

        /// <summary>
        /// Gets or sets a value that indicates if the handler that attaches to Java's
        /// <c>Thread.UncaughtExceptionHandler</c> is enabled. The default value is <c>true</c> (enabled).
        /// </summary>
        public bool EnableUncaughtExceptionHandler { get; set; } = true;

        /// <summary>
        /// Gets or sets how long the Java SDK waits for its events to be saved or sent. Most importantly, it's how
        /// long a crashing Java thread waits for the crash event to be saved before the app closes. The wait ends
        /// as soon as the event is saved. The default value is <c>null</c>, which keeps the Java SDK's default of
        /// 4 seconds on Android.
        /// </summary>
        /// <remarks>
        /// The Java SDK saves the crash event only after sending the events queued before it, so a longer wait keeps
        /// more crash events when the network is slow. A crash on the main thread freezes the app while it waits,
        /// though, and Android can report an ANR if that takes more than 5 seconds.
        /// The Java SDK also uses it for ANRs, tombstones and the shutdown hook. It doesn't affect the .NET SDK's
        /// <see cref="SentryOptions.FlushTimeout"/> or <see cref="SentryOptions.InitCacheFlushTimeout"/>.
        /// </remarks>
        public TimeSpan? FlushTimeout { get; set; }

        /// <summary>
        /// Gets or sets a value that indicates if uncaught Java errors will have their stack traces
        /// printed to the standard error stream. The default value is <c>false</c> (disabled).
        /// </summary>
        public bool PrintUncaughtStackTrace { get; set; } = false;

        /// <summary>
        /// Gets or sets the profiling sample rate, between 0.0 and 1.0.
        /// The default value is <c>null</c> (disabled).
        /// </summary>
        public double? ProfilesSampleRate { get; set; }

        /// <summary>
        /// Gets or sets the read timeout on the HTTP connection used by Java when sending data to Sentry.
        /// The default value is 5 seconds.
        /// </summary>
        public TimeSpan ReadTimeout { get; set; } = TimeSpan.FromSeconds(5);

        // ---------- Other ----------

        internal List<string>? InAppExcludes { get; private set; }
        internal List<string>? InAppIncludes { get; private set; }

        /// <summary>
        /// Add prefix to exclude from 'InApp' stacktrace list by the Android SDK.
        /// Note that this uses Java package names, not .NET namespaces.
        /// </summary>
        /// <param name="prefix">The string used to filter the stacktrace to be excluded from InApp.</param>
        /// <remarks>
        /// See https://docs.sentry.io/platforms/java/configuration/options/#in-app-exclude
        /// </remarks>
        /// <example>
        /// 'java.util.', 'org.apache.logging.log4j.'
        /// </example>
        public void AddInAppExclude(string prefix)
        {
            InAppExcludes ??= new List<string>();
            InAppExcludes.Add(prefix);
        }

        /// <summary>
        /// Add prefix to include as in 'InApp' stacktrace by the Android SDK.
        /// Note that this uses Java package names, not .NET namespaces.
        /// </summary>
        /// <param name="prefix">The string used to filter the stacktrace to be included in InApp.</param>
        /// <remarks>
        /// See https://docs.sentry.io/platforms/java/configuration/options/#in-app-include
        /// </remarks>
        /// <example>
        /// 'java.util.customcode.', 'io.sentry.samples.'
        /// </example>
        public void AddInAppInclude(string prefix)
        {
            InAppIncludes ??= new List<string>();
            InAppIncludes.Add(prefix);
        }

        /// <summary>
        /// Gets or sets a value that indicates if tracing features are enabled on the embedded Android SDK.
        /// The default value is <c>false</c> (disabled).
        /// </summary>
        public bool EnableTracing { get; set; } = false;

        /// <summary>
        /// Gets or sets a value that indicates if the <c>BeforeSend</c> callback set in
        /// <see cref="SentryOptions.SetBeforeSend(Func{SentryEvent, SentryHint, SentryEvent})"/> will be invoked for events
        /// that originate from the embedded Android SDK. The default value is <c>false</c> (disabled).
        /// </summary>
        /// <remarks>
        /// This is an experimental feature and is imperfect, as the .NET SDK and the embedded Android SDK don't
        /// implement all of the same features that may be present in the event graph. Some optional elements may
        /// be stripped away during the round-tripping between the two SDKs.  Use with caution.
        /// <para>
        /// <see cref="SentryEvent.Exception"/> is <c>null</c> for native crashes, so the callback must check it before
        /// using it. If the callback throws, the crash is not sent.
        /// </para>
        /// </remarks>
        public bool EnableBeforeSend { get; set; } = false;

        public class NativeExperimentalOptions
        {
            public NativeSentryReplayOptions SessionReplay { get; set; } = new();

            /// <summary>
            /// Gets or sets the strategy for how Sentry Native's signal handler interacts with the CLR/Mono
            /// signal handler.
            /// The default value is <see cref="Android.SignalHandlerStrategy.Default"/>.
            /// </summary>
            /// <remarks>
            /// .NET runtimes 10.0.0–10.0.3 (.NET SDKs 10.0.100–10.0.103) are not compatible with
            /// <see cref="Android.SignalHandlerStrategy.ChainAtStart"/>. On affected versions,
            /// the SDK automatically falls back to <see cref="Android.SignalHandlerStrategy.Default"/>.
            /// The issue was resolved in .NET runtime 10.0.4 (.NET SDK 10.0.200). See
            /// <see href="https://github.com/dotnet/runtime/pull/123346">dotnet/runtime#123346</see>.
            /// </remarks>
            public SignalHandlerStrategy SignalHandlerStrategy { get; set; } = SignalHandlerStrategy.Default;
        }

        public class NativeSentryReplayOptions
        {
            public double? OnErrorSampleRate { get; set; }
            public double? SessionSampleRate { get; set; }
            public bool MaskAllImages { get; set; } = true;
            public bool MaskAllText { get; set; } = true;

            internal HashSet<Type> MaskedControls { get; } = [];
            internal HashSet<Type> UnmaskedControls { get; } = [];

            internal bool IsSessionReplayEnabled => OnErrorSampleRate > 0.0 || SessionSampleRate > 0.0;

            /// <summary>
            /// Allows you to mask all controls of a particular type for session replay recordings.
            /// </summary>
            /// <typeparam name="T">The Type of control that should be masked</typeparam>
            /// <remarks>
            /// WARNING: In apps with complex user interfaces, consisting of hundreds of visual controls on a single
            /// page, this option may cause performance issues. In such cases, consider applying SessionReplay.Mask
            /// attributes to individual controls instead:
            /// <code>sentry:SessionReplay.Mask="Mask"</code>
            /// </remarks>
            public void MaskControlsOfType<T>()
            {
                MaskedControls.Add(typeof(T));
            }

            /// <summary>
            /// Allows you to unmask all controls of a particular type for session replay recordings.
            /// </summary>
            /// <typeparam name="T">The Type of control that should be unmasked</typeparam>
            /// <remarks>
            /// WARNING: In apps with complex user interfaces, consisting of hundreds of visual controls on a single
            /// page, this option may cause performance issues. In such cases, consider applying SessionReplay.Mask
            /// attributes to individual controls instead:
            /// <code>sentry:SessionReplay.Mask="Unmask"</code>
            /// </remarks>
            public void UnmaskControlsOfType<T>()
            {
                UnmaskedControls.Add(typeof(T));
            }

            internal bool IsTypeMaskingUsed => MaskedControls.Count > 0 || UnmaskedControls.Count > 0;
        }

        /// <summary>
        /// ExperimentalOptions
        /// </summary>
        public NativeExperimentalOptions ExperimentalOptions { get; set; } = new();
    }
}
