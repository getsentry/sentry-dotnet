using Sentry.Extensibility;
using Sentry.Infrastructure;
using Sentry.Internal;
using Sentry.Internal.Extensions;
using Sentry.Protocol.Envelopes;

namespace Sentry;

#if !SENTRY_UNITY
/// <summary>
/// Sentry SDK entrypoint.
/// </summary>
/// <remarks>
/// This is a facade to the SDK instance.
/// It allows safe static access to a client and scope management.
/// When the SDK is uninitialized, calls to this class result in no-op so no callbacks are invoked.
/// </remarks>
public
#endif
static partial class SentrySdk
{
    internal static IHub CurrentHub = DisabledHub.Instance;

    internal static SentryOptions? CurrentOptions => CurrentHub.GetSentryOptions();

    /// <summary>
    /// Last event id recorded in the current scope.
    /// </summary>
    public static SentryId LastEventId { [DebuggerStepThrough] get => CurrentHub.LastEventId; }

    internal static IHub InitHub(SentryOptions options)
    {
        options.SetupLogging();
        options.LogDiagnosticWarning();

        ProcessInfo.Instance ??= new ProcessInfo(options);

        // Locate the DSN
        var dsnString = options.SettingLocator.GetDsn();

        // If it's either explicitly disabled or we couldn't resolve the DSN
        // from anywhere else, return a disabled hub.
        if (Dsn.IsDisabled(dsnString))
        {
            options.LogWarning("Init called with an empty string as the DSN. Sentry SDK will be disabled.");
            return DisabledHub.Instance;
        }

        // Validate DSN for an early exception in case it's malformed
        var dsn = Dsn.Parse(dsnString);
        if (dsn.SecretKey != null)
        {
            options.LogWarning("The provided DSN that contains a secret key. This is not required and will be ignored.");
        }

        if (options.AlwaysAttachServerName && !options.AttachServerName)
        {
            options.LogWarning("AttachServerName = false has no effect in ASP.NET and ASP.NET Core apps, which always send the machine name. Set ServerName to send a different name.");
        }

#pragma warning disable CS0162 // Unreachable code detected
#pragma warning disable 0162 // Unreachable code on old .NET frameworks
        AotHelper.CheckIsTrimmed(options.DiagnosticLogger);
        options.LogDebug(AotHelper.IsTrimmed
            ? "This looks like a Native AOT application build."
            : "This doesn't look like a Native AOT application build."
        );
#pragma warning restore 0162
#pragma warning restore CS0162 // Unreachable code detected

        // This happens before the native SDKs get initialized
        options.ScopeDefaults = new ScopeDefaults(options);

        // Initialize native platform SDKs here
        if (options.InitNativeSdks)
        {
#if __IOS__
            InitSentryCocoaSdk(options);
#elif ANDROID
            InitSentryAndroidSdk(options);
#elif NET8_0_OR_GREATER
            // TODO: Is this working properly? Currently we don't have any way to check if the app is being compiled AOT
            // All we know is whether trimming has been enabled or not. I think at the moment we'll be initialising
            // SentryNative for managed applications when they've been trimmed!
            if (SentryNative.IsAvailable)
            {
                InitNativeSdk(options);
            }
#endif
        }

        // We init the hub after native SDK in case the native init needs to adapt some options.
        var hub = new Hub(options);

        // Run all post-init callbacks set up by native integrations.
        foreach (var callback in options.PostInitCallbacks)
        {
            callback.Invoke(hub);
        }
        options.PostInitCallbacks.Clear();

        // Default tags are applied per-event by the Enricher to events going through the .NET pipeline,
        // but native crashes are captured and uploaded by the native SDK without going through that pipeline.
        // Forward them to the scope observer so the native layer attaches them to crash reports.
        // Bypassing the .NET scope keeps scope.Tags identical between native and non-native apps.
        if (options is { EnableScopeSync: true, ScopeObserver: { } observer })
        {
            foreach (var tag in options.ScopeDefaults.Tags)
            {
                observer.SetTag(tag.Key, tag.Value);
            }
        }

        // Platform specific check for profiler misconfiguration.
#if __IOS__
        // No user-facing warning necessary - the integration is part of InitSentryCocoaSdk().
        Debug.Assert(options.IsProfilingEnabled == (options.TransactionProfilerFactory is not null));
#elif ANDROID
        LogWarningIfProfilingMisconfigured(options, " on Android");
#else
#if NET8_0_OR_GREATER
        if (AotHelper.IsTrimmed)
        {
            LogWarningIfProfilingMisconfigured(options, " for NativeAOT");
        }
        else
#endif
        {
            LogWarningIfProfilingMisconfigured(options, ", because ProfilingIntegration from package Sentry.Profiling" +
            " hasn't been registered. You can do that by calling 'options.AddProfilingIntegration()'");
        }
#endif

        return hub;
    }

    private static void LogWarningIfProfilingMisconfigured(SentryOptions options, string info)
    {
        if (options.IsProfilingEnabled && (options.TransactionProfilerFactory is null))
        {
            options.LogWarning("You've tried to enable profiling in options, but it is not available{0}.", info);
        }
    }

    /// <summary>
    /// Initializes the SDK while attempting to locate the DSN.
    /// </summary>
    /// <remarks>
    /// If the DSN is not found, the SDK will not change state.
    /// </remarks>
    /// <returns>An object that can be disposed to disable the Sentry SDK, if desired.</returns>
    /// <remarks>
    /// Disposing the result will flush previously-captured events and disable the SDK.
    /// In most cases there's no need to dispose the result.  There are only a few exceptions where it makes
    /// sense to dispose:
    /// <list type="bullet">
    /// <item>You have additional work to perform that you don't want Sentry to monitor.</item>
    /// <item>You have used <see cref="SentryOptions.DisableAppDomainProcessExitFlush"/>.</item>
    /// <item>You are integrating Sentry into an environment that has custom application lifetime events.</item>
    /// </list>
    /// </remarks>
    public static IDisposable Init() => Init((string?)null);

    /// <summary>
    /// Initializes the SDK with the specified DSN.
    /// </summary>
    /// <remarks>
    /// An empty string is interpreted as a disabled SDK.
    /// </remarks>
    /// <seealso href="https://develop.sentry.dev/sdk/overview/#usage-for-end-users"/>
    /// <param name="dsn">The dsn.</param>
    /// <returns>An object that can be disposed to disable the Sentry SDK, if desired.</returns>
    /// <remarks>
    /// Disposing the result will flush previously-captured events and disable the SDK.
    /// In most cases there's no need to dispose the result.  There are only a few exceptions where it makes
    /// sense to dispose:
    /// <list type="bullet">
    /// <item>You have additional work to perform that you don't want Sentry to monitor.</item>
    /// <item>You have used <see cref="SentryOptions.DisableAppDomainProcessExitFlush"/>.</item>
    /// <item>You are integrating Sentry into an environment that has custom application lifetime events.</item>
    /// </list>
    /// </remarks>
    public static IDisposable Init(string? dsn) => !Dsn.IsDisabled(dsn)
        ? Init(c => c.Dsn = dsn)
        : DisabledHub.Instance;

    /// <summary>
    /// Initializes the SDK with an optional configuration options callback.
    /// </summary>
    /// <param name="configureOptions">The configuration options callback.</param>
    /// <returns>An object that can be disposed to disable the Sentry SDK, if desired.</returns>
    /// <remarks>
    /// Disposing the result will flush previously-captured events and disable the SDK.
    /// In most cases there's no need to dispose the result.  There are only a few exceptions where it makes
    /// sense to dispose:
    /// <list type="bullet">
    /// <item>You have additional work to perform that you don't want Sentry to monitor.</item>
    /// <item>You have used <see cref="SentryOptions.DisableAppDomainProcessExitFlush"/>.</item>
    /// <item>You are integrating Sentry into an environment that has custom application lifetime events.</item>
    /// </list>
    /// </remarks>
    public static IDisposable Init(Action<SentryOptions>? configureOptions)
    {
        var options = new SentryOptions();
        configureOptions?.Invoke(options);

        return Init(options);
    }

    /// <summary>
    /// Initializes the SDK with the specified options instance.
    /// </summary>
    /// <param name="options">The options instance</param>
    /// <remarks>
    /// Used by integrations which have their own delegates.
    /// </remarks>
    /// <returns>An object that can be disposed to disable the Sentry SDK, if desired.</returns>
    /// <remarks>
    /// Disposing the result will flush previously-captured events and disable the SDK.
    /// In most cases there's no need to dispose the result.  There are only a few exceptions where it makes
    /// sense to dispose:
    /// <list type="bullet">
    /// <item>You have additional work to perform that you don't want Sentry to monitor.</item>
    /// <item>You have used <see cref="SentryOptions.DisableAppDomainProcessExitFlush"/>.</item>
    /// <item>You are integrating Sentry into an environment that has custom application lifetime events.</item>
    /// </list>
    /// </remarks>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static IDisposable Init(SentryOptions options) => UseHub(InitHub(options));

    internal static IDisposable UseHub(IHub hub)
    {
        var oldHub = Interlocked.Exchange(ref CurrentHub, hub);
        (oldHub as IDisposable)?.Dispose();
        return new DisposeHandle(hub);
    }

    /// <summary>
    /// Flushes the queue of captured events until the timeout set in <see cref="SentryOptions.FlushTimeout"/>
    /// is reached.
    /// </summary>
    /// <remarks>
    /// Blocks synchronously. Prefer <see cref="FlushAsync()"/> in async code.
    /// </remarks>
    [DebuggerStepThrough]
    public static void Flush() => CurrentHub.Flush();

    /// <summary>
    /// Flushes the queue of captured events until the timeout is reached.
    /// </summary>
    /// <param name="timeout">The amount of time allowed for flushing.</param>
    /// <remarks>
    /// Blocks synchronously. Prefer <see cref="FlushAsync(TimeSpan)"/> in async code.
    /// </remarks>
    [DebuggerStepThrough]
    public static void Flush(TimeSpan timeout) => CurrentHub.Flush(timeout);

    /// <summary>
    /// Flushes the queue of captured events until the timeout set in <see cref="SentryOptions.FlushTimeout"/>
    /// is reached.
    /// </summary>
    /// <returns>A task to await for the flush operation.</returns>
    [DebuggerStepThrough]
    public static Task FlushAsync() => CurrentHub.FlushAsync();

    /// <summary>
    /// Flushes the queue of captured events until the timeout is reached.
    /// </summary>
    /// <param name="timeout">The amount of time allowed for flushing.</param>
    /// <returns>A task to await for the flush operation.</returns>
    [DebuggerStepThrough]
    public static Task FlushAsync(TimeSpan timeout) => CurrentHub.FlushAsync(timeout);

    /// <summary>
    /// Close the SDK.
    /// </summary>
    /// <remarks>
    /// Flushes the events and disables the SDK.
    /// This method is mostly used for testing the library since
    /// Init returns a IDisposable that can be used to shutdown the SDK.
    /// </remarks>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static void Close()
    {
        var oldHub = Interlocked.Exchange(ref CurrentHub, DisabledHub.Instance);
        (oldHub as IDisposable)?.Dispose();
        ProcessInfo.Instance = null;
    }

    private class DisposeHandle : IDisposable
    {
        private IHub _localHub;
        public DisposeHandle(IHub hub) => _localHub = hub;

        public void Dispose()
        {
            _ = Interlocked.CompareExchange(ref CurrentHub, DisabledHub.Instance, _localHub);
            (_localHub as IDisposable)?.Dispose();
            _localHub = null!;
        }
    }

    /// <summary>
    /// Whether the SDK is enabled or not.
    /// </summary>
    public static bool IsEnabled { [DebuggerStepThrough] get => CurrentHub.IsEnabled; }

    /// <inheritdoc cref="IHub.Logger" />
    public static SentryStructuredLogger Logger { [DebuggerStepThrough] get => CurrentHub.Logger; }

    /// <inheritdoc cref="IHub.Metrics" />
    public static SentryMetricEmitter Metrics { [DebuggerStepThrough] get => CurrentHub.Metrics; }

    /// <summary>
    /// Creates a new scope that will terminate when disposed.
    /// </summary>
    /// <remarks>
    /// Pushes a new scope while inheriting the current scope's data.
    /// </remarks>
    /// <param name="state">A state object to be added to the scope.</param>
    /// <returns>A disposable that when disposed, ends the created scope.</returns>
    [DebuggerStepThrough]
    public static IDisposable PushScope<TState>(TState state) => CurrentHub.PushScope(state);

    /// <summary>
    /// Creates a new scope that will terminate when disposed.
    /// </summary>
    /// <returns>A disposable that when disposed, ends the created scope.</returns>
    [DebuggerStepThrough]
    public static IDisposable PushScope() => CurrentHub.PushScope();

    /// <summary>
    /// <para>
    /// Binds the client to the current scope.
    /// </para>
    /// <para>
    /// This might be used to bind a client with a different DSN or configuration (e.g. so that a particular thread or
    /// part of the application sends events to a different Sentry project).
    /// </para>
    /// </summary>
    /// <param name="client">The client.</param>
    [DebuggerStepThrough]
    public static void BindClient(ISentryClient client) => CurrentHub.BindClient(client);

    /// <summary>
    /// Adds a breadcrumb to the current Scope.
    /// </summary>
    /// <param name="message">
    /// If a message is provided it’s rendered as text and the whitespace is preserved.
    /// Very long text might be abbreviated in the UI.</param>
    /// <param name="category">
    /// Categories are dotted strings that indicate what the crumb is or where it comes from.
    /// Typically it’s a module name or a descriptive string.
    /// For instance ui.click could be used to indicate that a click happened in the UI or flask could be used to indicate that the event originated in the Flask framework.
    /// </param>
    /// <param name="type">
    /// The type of breadcrumb.
    /// The default type is default which indicates no specific handling.
    /// Other types are currently http for HTTP requests and navigation for navigation events.
    /// <seealso href="https://develop.sentry.dev/sdk/event-payloads/breadcrumbs/#breadcrumb-types"/>
    /// </param>
    /// <param name="data">
    /// Data associated with this breadcrumb.
    /// Contains a sub-object whose contents depend on the breadcrumb type.
    /// Additional parameters that are unsupported by the type are rendered as a key/value table.
    /// </param>
    /// <param name="level">Breadcrumb level.</param>
    /// <seealso href="https://develop.sentry.dev/sdk/event-payloads/breadcrumbs/"/>
    [DebuggerStepThrough]
    public static void AddBreadcrumb(
        string message,
        string? category = null,
        string? type = null,
        IDictionary<string, string>? data = null,
        BreadcrumbLevel level = default)
        => CurrentHub.AddBreadcrumb(message, category, type, data, level);

    /// <summary>
    /// Adds a breadcrumb to the current scope.
    /// </summary>
    /// <remarks>
    /// This overload is intended to be used by integrations only.
    /// The objective is to allow better testability by allowing control of the timestamp set to the breadcrumb.
    /// </remarks>
    /// <param name="clock">An optional <see cref="ISystemClock"/>.</param>
    /// <param name="message">The message.</param>
    /// <param name="category">The category.</param>
    /// <param name="type">The type.</param>
    /// <param name="data">The data.</param>
    /// <param name="level">The level.</param>
    [DebuggerStepThrough]
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static void AddBreadcrumb(
        ISystemClock? clock,
        string message,
        string? category = null,
        string? type = null,
        IDictionary<string, string>? data = null,
        BreadcrumbLevel level = default)
        => CurrentHub.AddBreadcrumb(clock, message, category, type, data, level);

    /// <summary>
    /// Adds a breadcrumb to the current Scope.
    /// </summary>
    /// <param name="breadcrumb">The breadcrumb to be added</param>
    /// <param name="hint">A hint providing additional context that can be used in the BeforeBreadcrumb callback</param>
    /// <see cref="AddBreadcrumb(string, string?, string?, IDictionary{string, string}?, BreadcrumbLevel)"/>
    [DebuggerStepThrough]
    public static void AddBreadcrumb(Breadcrumb breadcrumb, SentryHint? hint = null)
        => CurrentHub.AddBreadcrumb(breadcrumb, hint);

    /// <summary>
    /// Configures the scope through the callback.
    /// </summary>
    /// <param name="configureScope">The configure scope callback.</param>
    [DebuggerStepThrough]
    public static void ConfigureScope(Action<Scope> configureScope)
        => CurrentHub.ConfigureScope(configureScope);

    /// <summary>
    /// Configures the scope through the callback.
    /// <example>
    /// <code>
    /// object someValue = ...;
    /// SentrySdk.ConfigureScope(static (scope, arg) => scope.SetExtra("key", arg), someValue);
    /// </code>
    /// </example>
    /// </summary>
    /// <param name="configureScope">The configure scope callback.</param>
    /// <param name="arg">The argument to pass to the configure scope callback.</param>
    public static void ConfigureScope<TArg>(Action<Scope, TArg> configureScope, TArg arg)
        => CurrentHub.ConfigureScope(configureScope, arg);

    /// <summary>
    /// Configures the scope through the callback asynchronously.
    /// </summary>
    /// <param name="configureScope">The configure scope callback.</param>
    /// <returns>A task that completes when the callback is done or a completed task if the SDK is disabled.</returns>
    [DebuggerStepThrough]
    public static Task ConfigureScopeAsync(Func<Scope, Task> configureScope)
        => CurrentHub.ConfigureScopeAsync(configureScope);

    /// <summary>
    /// Configures the scope through the callback asynchronously.
    /// <example>
    /// <code>
    /// object someValue = ...;
    /// SentrySdk.ConfigureScopeAsync(static async (scope, arg) =>
    /// {
    ///     scope.SetExtra("key", arg);
    /// }, someValue);
    /// </code>
    /// </example>
    /// </summary>
    /// <param name="configureScope">The configure scope callback.</param>
    /// <param name="arg">The argument to pass to the configure scope callback.</param>
    /// <returns>A task that completes when the callback is done or a completed task if the SDK is disabled.</returns>
    [DebuggerStepThrough]
    public static Task ConfigureScopeAsync<TArg>(Func<Scope, TArg, Task> configureScope, TArg arg)
        => CurrentHub.ConfigureScopeAsync(configureScope, arg);

    /// <summary>
    /// Sets a tag on the current scope.
    /// </summary>
    [DebuggerStepThrough]
    public static void SetTag(string key, string value)
        => CurrentHub.SetTag(key, value);

    /// <summary>
    /// Removes a tag from the current scope.
    /// </summary>
    [DebuggerStepThrough]
    public static void UnsetTag(string key)
        => CurrentHub.UnsetTag(key);

    /// <inheritdoc cref="ISentryClient.CaptureEnvelope"/>
    [DebuggerStepThrough]
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static bool CaptureEnvelope(Envelope envelope)
        => CurrentHub.CaptureEnvelope(envelope);

    /// <summary>
    /// Captures the event, passing a hint, using the specified scope.
    /// </summary>
    /// <param name="evt">The event.</param>
    /// <param name="scope">The scope.</param>
    /// <param name="hint">a hint for the event.</param>
    /// <returns>The Id of the event.</returns>
    [DebuggerStepThrough]
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static SentryId CaptureEvent(SentryEvent evt, Scope? scope = null, SentryHint? hint = null)
        => CurrentHub.CaptureEvent(evt, scope, hint);

    /// <summary>
    /// Captures an event with a configurable scope.
    /// </summary>
    /// <remarks>
    /// This allows modifying a scope without affecting other events.
    /// </remarks>
    /// <param name="evt">The event.</param>
    /// <param name="configureScope">The callback to configure the scope.</param>
    /// <returns>The Id of the event.</returns>
    [DebuggerStepThrough]
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static SentryId CaptureEvent(SentryEvent evt, Action<Scope> configureScope)
        => CurrentHub.CaptureEvent(evt, null, configureScope);

    /// <summary>
    /// Captures an event with a configurable scope.
    /// </summary>
    /// <remarks>
    /// This allows modifying a scope without affecting other events.
    /// </remarks>
    /// <param name="evt">The event.</param>
    /// <param name="hint">An optional hint to be provided with the event</param>
    /// <param name="configureScope">The callback to configure the scope.</param>
    /// <returns>The Id of the event.</returns>
    [DebuggerStepThrough]
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static SentryId CaptureEvent(SentryEvent evt, SentryHint? hint, Action<Scope> configureScope)
        => CurrentHub.CaptureEvent(evt, hint, configureScope);

    /// <summary>
    /// Captures the exception.
    /// </summary>
    /// <param name="exception">The exception.</param>
    /// <returns>The Id of the event.</returns>
    [DebuggerStepThrough]
    public static SentryId CaptureException(Exception exception)
        => CurrentHub.CaptureException(exception);

    /// <summary>
    /// Captures the exception, explicitly marking it as handled or unhandled.
    /// </summary>
    /// <param name="exception">The exception.</param>
    /// <param name="handled">Whether the exception was handled. Recorded on the exception, overriding any flag
    /// previously set on it, including one set via <see cref="SentryExceptionExtensions.SetSentryMechanism"/>.</param>
    /// <param name="terminal">Whether the app crashed. Only used when <paramref name="handled"/> is
    /// <c>false</c>. If <c>true</c>, the session ends as crashed and the active transaction is aborted.</param>
    /// <returns>The Id of the event.</returns>
    [DebuggerStepThrough]
    public static SentryId CaptureException(Exception exception, bool handled, bool terminal = false)
        => CurrentHub.CaptureException(exception, handled, terminal);

    /// <summary>
    /// Captures the exception with a configurable scope.
    /// </summary>
    /// <remarks>
    /// This allows modifying a scope without affecting other events.
    /// </remarks>
    /// <param name="exception">The exception.</param>
    /// <param name="configureScope">The callback to configure the scope.</param>
    /// <returns>The Id of the event.</returns>
    [DebuggerStepThrough]
    public static SentryId CaptureException(Exception exception, Action<Scope> configureScope)
        => CurrentHub.CaptureException(exception, configureScope);

    /// <summary>
    /// Captures the exception with a configurable scope, explicitly marking it as handled or unhandled and
    /// whether it terminated the application.
    /// </summary>
    /// <remarks>
    /// This allows modifying a scope without affecting other events.
    /// </remarks>
    /// <param name="exception">The exception.</param>
    /// <param name="handled">Whether the exception was handled. Recorded on the exception, overriding any flag
    /// previously set on it, including one set via <see cref="SentryExceptionExtensions.SetSentryMechanism"/>.</param>
    /// <param name="terminal">Whether the app crashed. Only used when <paramref name="handled"/> is
    /// <c>false</c>. If <c>true</c>, the session ends as crashed and the active transaction is aborted.</param>
    /// <param name="configureScope">The callback to configure the scope.</param>
    /// <returns>The Id of the event.</returns>
    [DebuggerStepThrough]
    public static SentryId CaptureException(Exception exception, bool handled, bool terminal,
        Action<Scope> configureScope)
        => CurrentHub.CaptureException(exception, handled, terminal, configureScope);

    /// <summary>
    /// Captures the message.
    /// </summary>
    /// <param name="message">The message to send.</param>
    /// <param name="level">The message level.</param>
    /// <returns>The Id of the event.</returns>
    [DebuggerStepThrough]
    public static SentryId CaptureMessage(string message, SentryLevel level = SentryLevel.Info)
        => CurrentHub.CaptureMessage(message, level);

    /// <summary>
    /// Captures the message with a configurable scope.
    /// </summary>
    /// <remarks>
    /// This allows modifying a scope without affecting other events.
    /// </remarks>
    /// <param name="message">The message to send.</param>
    /// <param name="configureScope">The callback to configure the scope.</param>
    /// <param name="level">The message level.</param>
    /// <returns>The Id of the event.</returns>
    [DebuggerStepThrough]
    public static SentryId CaptureMessage(string message, Action<Scope> configureScope, SentryLevel level = SentryLevel.Info)
        => CurrentHub.CaptureMessage(message, configureScope, level);

    /// <inheritdoc cref="HubExtensions.CaptureFeedback(IHub, SentryFeedback, Action{Scope}, SentryHint)"/>
    [DebuggerStepThrough]
    public static SentryId CaptureFeedback(SentryFeedback feedback, Action<Scope> configureScope, SentryHint? hint = null)
        => CurrentHub.CaptureFeedback(feedback, configureScope, hint);

    /// <inheritdoc cref="IHub.CaptureFeedback(SentryFeedback, out CaptureFeedbackResult, Action{Scope}, SentryHint)"/>
    [DebuggerStepThrough]
    public static SentryId CaptureFeedback(SentryFeedback feedback, out CaptureFeedbackResult result,
        Action<Scope> configureScope, SentryHint? hint = null)
        => CurrentHub.CaptureFeedback(feedback, out result, configureScope, hint);

    /// <inheritdoc cref="SentryClientExtensions.CaptureFeedback(ISentryClient, SentryFeedback, Scope, SentryHint)"/>
    [DebuggerStepThrough]
    public static SentryId CaptureFeedback(SentryFeedback feedback, Scope? scope = null, SentryHint? hint = null)
        => CurrentHub.CaptureFeedback(feedback, scope, hint);

    /// <inheritdoc cref="ISentryClient.CaptureFeedback(SentryFeedback, out CaptureFeedbackResult, Scope, SentryHint)"/>
    [DebuggerStepThrough]
    public static SentryId CaptureFeedback(SentryFeedback feedback, out CaptureFeedbackResult result,
        Scope? scope = null, SentryHint? hint = null)
        => CurrentHub.CaptureFeedback(feedback, out result, scope, hint);

    /// <summary>
    /// Captures feedback from the user.
    /// </summary>
    [DebuggerStepThrough]
    public static SentryId CaptureFeedback(string message, string? contactEmail = null, string? name = null,
        string? replayId = null, string? url = null, SentryId? associatedEventId = null, Scope? scope = null,
        SentryHint? hint = null)
        => CurrentHub.CaptureFeedback(new SentryFeedback(message, contactEmail, name, replayId, url, associatedEventId),
            scope, hint);

    /// <summary>
    /// Captures a transaction.
    /// </summary>
    /// <remarks>
    /// Note: this method is NOT meant to be called from user code!
    /// Instead, call <see cref="ISpan.Finish()"/> on the transaction.
    /// </remarks>
    [DebuggerStepThrough]
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static void CaptureTransaction(SentryTransaction transaction)
        => CurrentHub.CaptureTransaction(transaction);

    /// <summary>
    /// Captures a transaction.
    /// </summary>
    /// <remarks>
    /// Note: this method is NOT meant to be called from user code!
    /// Instead, call <see cref="ISpan.Finish()"/> on the transaction.
    /// </remarks>
    [DebuggerStepThrough]
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static void CaptureTransaction(SentryTransaction transaction, Scope? scope, SentryHint? hint)
        => CurrentHub.CaptureTransaction(transaction, scope, hint);

    /// <summary>
    /// Captures a session update.
    /// </summary>
    [DebuggerStepThrough]
    public static void CaptureSession(SessionUpdate sessionUpdate)
        => CurrentHub.CaptureSession(sessionUpdate);

    /// <summary>
    /// Captures a check-in.
    /// </summary>
    /// <remarks>
    /// Capturing a check-in returns an ID. The ID can be used to update the status. I.e. to update a check-in you
    /// captured from `CheckInStatus.InProgress` to `CheckInStatus.Ok`.
    /// </remarks>
    /// <param name="monitorSlug">
    /// The slug of the monitor. When you create a monitor in Sentry, its slug is derived from the monitor name.
    /// Copy it from the monitor's details page.
    /// </param>
    /// <param name="status">The status of the check-in.</param>
    /// <param name="sentryId">The <see cref="SentryId"/> associated with the check-in.</param>
    /// <param name="duration">The duration of the check-in.</param>
    /// <param name="scope">The scope of the check-in.</param>
    /// <param name="configureMonitorOptions">
    /// Optional monitor config, sent with the check-in. Sentry creates or updates the monitor from it.
    /// </param>
    /// <returns>The ID of the check-in.</returns>
    [DebuggerStepThrough]
    public static SentryId CaptureCheckIn(string monitorSlug,
        CheckInStatus status,
        SentryId? sentryId = null,
        TimeSpan? duration = null,
        Scope? scope = null,
        Action<SentryMonitorOptions>? configureMonitorOptions = null)
        => CurrentHub.CaptureCheckIn(
            monitorSlug,
            status,
            sentryId,
            duration,
            scope,
            configureMonitorOptions);

    /// <summary>
    /// Runs <paramref name="job"/> and reports it to the cron monitor <paramref name="monitorSlug"/>: an
    /// in-progress check-in before the job starts, then an ok or error check-in with the job's duration.
    /// Exceptions thrown by the job are rethrown.
    /// </summary>
    /// <remarks>
    /// The job runs in its own scope. Unless a span is active, each run gets a new trace, shared by its check-ins
    /// and any events captured while it runs.
    /// </remarks>
    /// <example>
    /// <code>
    /// SentrySdk.WithMonitor("nightly-cleanup", () => Cleanup(), options =>
    /// {
    ///     options.Interval("0 3 * * *");
    ///     options.CheckInMargin = TimeSpan.FromMinutes(5);
    /// });
    /// </code>
    /// </example>
    /// <param name="monitorSlug">
    /// The slug of the monitor. When you create a monitor in Sentry, its slug is derived from the monitor name.
    /// Copy it from the monitor's details page.
    /// </param>
    /// <param name="job">The job to run.</param>
    /// <param name="configureMonitorOptions">
    /// Optional monitor config, sent with the in-progress check-in. Sentry creates or updates the monitor from it.
    /// </param>
    [DebuggerStepThrough]
    public static void WithMonitor(
        string monitorSlug,
        Action job,
        Action<SentryMonitorOptions>? configureMonitorOptions = null)
        => CurrentHub.WithMonitor(monitorSlug, job, configureMonitorOptions);

    /// <inheritdoc cref="WithMonitor(string, Action, Action{SentryMonitorOptions}?)"/>
    /// <returns>The value returned by <paramref name="job"/>.</returns>
    /// <remarks>
    /// The job runs in its own scope. Unless a span is active, each run gets a new trace, shared by its check-ins
    /// and any events captured while it runs.
    /// For a job that returns a task, use <c>WithMonitorAsync</c>.
    /// </remarks>
    /// <exception cref="ArgumentException"><typeparamref name="T"/> is a <see cref="Task"/> or <see cref="ValueTask"/> type.</exception>
    [DebuggerStepThrough]
    public static T WithMonitor<T>(
        string monitorSlug,
        Func<T> job,
        Action<SentryMonitorOptions>? configureMonitorOptions = null)
        => CurrentHub.WithMonitor(monitorSlug, job, configureMonitorOptions);

    /// <summary>
    /// Runs <paramref name="job"/> and reports it to the cron monitor <paramref name="monitorSlug"/>: an
    /// in-progress check-in before the job starts, then an ok or error check-in with the job's duration
    /// once the returned task completes. Exceptions thrown by the job are rethrown.
    /// </summary>
    /// <remarks>
    /// The job runs in its own scope. Unless a span is active, each run gets a new trace, shared by its check-ins
    /// and any events captured while it runs.
    /// </remarks>
    /// <example>
    /// <code>
    /// await SentrySdk.WithMonitorAsync("nightly-cleanup", async () => await CleanupAsync(), options =>
    /// {
    ///     options.Interval("0 3 * * *");
    ///     options.CheckInMargin = TimeSpan.FromMinutes(5);
    /// });
    /// </code>
    /// </example>
    /// <param name="monitorSlug">
    /// The slug of the monitor. When you create a monitor in Sentry, its slug is derived from the monitor name.
    /// Copy it from the monitor's details page.
    /// </param>
    /// <param name="job">The job to run.</param>
    /// <param name="configureMonitorOptions">
    /// Optional monitor config, sent with the in-progress check-in. Sentry creates or updates the monitor from it.
    /// </param>
    [DebuggerStepThrough]
    public static Task WithMonitorAsync(
        string monitorSlug,
        Func<Task> job,
        Action<SentryMonitorOptions>? configureMonitorOptions = null)
        => CurrentHub.WithMonitorAsync(monitorSlug, job, configureMonitorOptions);

    /// <inheritdoc cref="WithMonitorAsync(string, Func{Task}, Action{SentryMonitorOptions}?)"/>
    /// <returns>The value returned by <paramref name="job"/>.</returns>
    [DebuggerStepThrough]
    public static Task<T> WithMonitorAsync<T>(
        string monitorSlug,
        Func<Task<T>> job,
        Action<SentryMonitorOptions>? configureMonitorOptions = null)
        => CurrentHub.WithMonitorAsync(monitorSlug, job, configureMonitorOptions);

    /// <summary>
    /// Starts a transaction if there is not already one active on the scope, otherwise starts a new child span on the
    /// currently active transaction.
    /// </summary>
    public static ISpan StartSpan(string operation, string description) => CurrentHub.StartSpan(operation, description);

    /// <summary>
    /// Starts a transaction.
    /// </summary>
    [DebuggerStepThrough]
    public static ITransactionTracer StartTransaction(
        ITransactionContext context,
        IReadOnlyDictionary<string, object?> customSamplingContext)
        => CurrentHub.StartTransaction(context, customSamplingContext);

    /// <summary>
    /// Starts a transaction.
    /// </summary>
    [DebuggerStepThrough]
    internal static ITransactionTracer StartTransaction(
        ITransactionContext context,
        IReadOnlyDictionary<string, object?> customSamplingContext,
        DynamicSamplingContext? dynamicSamplingContext)
        => CurrentHub.StartTransaction(context, customSamplingContext, dynamicSamplingContext);

    /// <summary>
    /// Starts a transaction.
    /// </summary>
    [DebuggerStepThrough]
    public static ITransactionTracer StartTransaction(ITransactionContext context)
        => CurrentHub.StartTransaction(context);

    /// <summary>
    /// Starts a transaction.
    /// </summary>
    [DebuggerStepThrough]
    public static ITransactionTracer StartTransaction(string name, string operation)
        => CurrentHub.StartTransaction(name, operation);

    /// <summary>
    /// Starts a transaction.
    /// </summary>
    [DebuggerStepThrough]
    public static ITransactionTracer StartTransaction(string name, string operation, string? description)
        => CurrentHub.StartTransaction(name, operation, description);

    /// <summary>
    /// Starts a transaction.
    /// </summary>
    [DebuggerStepThrough]
    public static ITransactionTracer StartTransaction(string name, string operation, SentryTraceHeader traceHeader)
        => CurrentHub.StartTransaction(name, operation, traceHeader);

    /// <summary>
    /// Records a transaction that has already completed elsewhere — for example, spans measured on another
    /// machine or process and replayed through a proxy. See
    /// <see cref="HubExtensions.RecordTransaction(IHub, string, string, DateTimeOffset, TimeSpan, SentryId?, SpanId?, SpanId?, Action{ITransactionRecorder}?)"/>.
    /// </summary>
    [DebuggerStepThrough]
    public static SentryId RecordTransaction(
        string name,
        string operation,
        DateTimeOffset startTimestamp,
        TimeSpan duration,
        SentryId? traceId = null,
        SpanId? spanId = null,
        SpanId? parentSpanId = null,
        Action<ITransactionRecorder>? configure = null)
        => CurrentHub.RecordTransaction(name, operation, startTimestamp, duration, traceId, spanId, parentSpanId, configure);

    /// <summary>
    /// Binds specified exception the specified span.
    /// </summary>
    /// <remarks>
    /// This method is used internally and is not meant for public use.
    /// </remarks>
    [DebuggerStepThrough]
    public static void BindException(Exception exception, ISpan span)
        => CurrentHub.BindException(exception, span);

    /// <summary>
    /// Gets the currently active transaction.
    /// </summary>
    [DebuggerStepThrough]
    public static ITransactionTracer? GetTransaction() => CurrentHub.GetTransaction();

    /// <summary>
    /// Gets the last active span
    /// </summary>
    [DebuggerStepThrough]
    public static ISpan? GetSpan()
        => CurrentHub.GetSpan();

    /// <summary>
    /// Gets the Sentry trace header of the parent that allows tracing across services
    /// </summary>
    [DebuggerStepThrough]
    public static SentryTraceHeader? GetTraceHeader()
        => CurrentHub.GetTraceHeader();

    /// <summary>
    /// Gets the Sentry "baggage" header that allows tracing across services
    /// </summary>
    [DebuggerStepThrough]
    public static BaggageHeader? GetBaggage()
        => CurrentHub.GetBaggage();

    /// <summary>
    /// Gets the W3C Trace Context traceparent header that allows tracing across services
    /// </summary>
    [DebuggerStepThrough]
    public static W3CTraceparentHeader? GetTraceparentHeader()
        => CurrentHub.GetTraceparentHeader();

    /// <summary>
    /// Continues a trace based on HTTP header values provided as strings.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The trace is stored in the scope's propagation context, so subsequent events carry the same trace ID and
    /// outgoing requests propagate it, even when tracing is disabled. This method does not start a transaction:
    /// to record one, pass the returned context to <see cref="StartTransaction(ITransactionContext)"/>.
    /// Also pass a <paramref name="name"/> and <paramref name="operation"/>, or the transaction is discarded when it finishes.
    /// </para>
    /// <para>
    /// A new trace with a random trace ID and span ID is started if no "sentry-trace" header is provided, or if the
    /// baggage header's org ID doesn't match <see cref="SentryOptions.OrgId"/> (see <see cref="SentryOptions.StrictTraceContinuation"/>).
    /// </para>
    /// </remarks>
    [DebuggerStepThrough]
    public static TransactionContext ContinueTrace(
        string? traceHeader,
        string? baggageHeader,
        string? name = null,
        string? operation = null)
        => CurrentHub.ContinueTrace(traceHeader, baggageHeader, name, operation);

    /// <summary>
    /// Continues a trace based on HTTP header values.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The trace is stored in the scope's propagation context, so subsequent events carry the same trace ID and
    /// outgoing requests propagate it, even when tracing is disabled. This method does not start a transaction:
    /// to record one, pass the returned context to <see cref="StartTransaction(ITransactionContext)"/>.
    /// Also pass a <paramref name="name"/> and <paramref name="operation"/>, or the transaction is discarded when it finishes.
    /// </para>
    /// <para>
    /// A new trace with a random trace ID and span ID is started if no "sentry-trace" header is provided, or if the
    /// baggage header's org ID doesn't match <see cref="SentryOptions.OrgId"/> (see <see cref="SentryOptions.StrictTraceContinuation"/>).
    /// </para>
    /// </remarks>
    [DebuggerStepThrough]
    public static TransactionContext ContinueTrace(
        SentryTraceHeader? traceHeader,
        BaggageHeader? baggageHeader,
        string? name = null,
        string? operation = null)
        => CurrentHub.ContinueTrace(traceHeader, baggageHeader, name, operation);

    /// <inheritdoc cref="IHub.IsSessionActive"/>
    public static bool IsSessionActive { [DebuggerStepThrough] get => CurrentHub.IsSessionActive; }

    /// <inheritdoc cref="IHub.StartSession"/>
    [DebuggerStepThrough]
    public static void StartSession()
        => CurrentHub.StartSession();

    /// <inheritdoc cref="IHub.EndSession"/>
    [DebuggerStepThrough]
    public static void EndSession(SessionEndStatus status = SessionEndStatus.Exited)
        => CurrentHub.EndSession(status);

    /// <inheritdoc cref="IHub.PauseSession"/>
    [DebuggerStepThrough]
    public static void PauseSession()
        => CurrentHub.PauseSession();

    /// <inheritdoc cref="IHub.ResumeSession"/>
    [DebuggerStepThrough]
    public static void ResumeSession()
        => CurrentHub.ResumeSession();

    /// <summary>
    /// Deliberately crashes an application, which is useful for testing and demonstration purposes.
    /// </summary>
    /// <remarks>
    /// The method is marked obsolete only to discourage accidental misuse.
    /// We do not intend to remove it.
    /// </remarks>
    [Obsolete("WARNING: This method deliberately causes a crash, and should not be used in a real application.")]
    public static void CauseCrash(CrashType crashType)
    {
        var info = $"{nameof(SentrySdk)}.{nameof(CauseCrash)}({nameof(CrashType)}.{crashType})";
        var msg = $"This exception was caused deliberately by {info}.";
        CurrentOptions?.LogDebug("Triggering a deliberate exception because {0} was called", info);

        switch (crashType)
        {
            case CrashType.Managed:
                throw new ApplicationException(msg);

            case CrashType.ManagedBackgroundThread:
                var thread = new Thread(() => throw new ApplicationException(msg));
                thread.Start();
                break;

#if ANDROID
            case CrashType.Java:
                JavaSdk.Android.Supplemental.Buggy.ThrowRuntimeException(msg);
                break;

            case CrashType.JavaBackgroundThread:
                JavaSdk.Android.Supplemental.Buggy.ThrowRuntimeExceptionOnBackgroundThread(msg);
                break;

            case CrashType.Native:
                NativeCrash();
                break;
#elif __IOS__
            case CrashType.Native:
                SentryCocoaSdk.Crash();
                break;
#elif NET8_0_OR_GREATER
            case CrashType.Native:
                if (!SentryNative.IsAvailable)
                {
                    CurrentOptions?.LogError("The support for capturing native crashes is limited to AOT compilation on platforms with SentryNative support.");
                    return;
                }

                if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                {
                    NativeStrlenMSVCRT(IntPtr.Zero);
                }
                else
                {
                    NativeStrlenLibC(IntPtr.Zero);
                }
                break;
#endif
            default:
                throw new ArgumentOutOfRangeException(nameof(crashType), crashType, null);
        }
        CurrentOptions?.LogWarning("Something went wrong in {0}, execution should never reach this.", info);
    }

#if ANDROID
    [System.Runtime.InteropServices.DllImport("libsentrysupplemental.so", EntryPoint = "crash")]
    private static extern void NativeCrash();
#elif NET8_0_OR_GREATER
    [DllImport("msvcrt", EntryPoint = "strlen")]
    private static extern IntPtr NativeStrlenMSVCRT(IntPtr str);

    [DllImport("libc", EntryPoint = "strlen")]
    private static extern IntPtr NativeStrlenLibC(IntPtr strt);
#endif
}
