using ObjCRuntime;
using Sentry.Extensibility;
using Sentry.Integrations;

namespace Sentry.Cocoa;

/// <summary>
/// When AOT Compiling iOS applications, the AppDomain UnhandledExceptionHandler doesn't fire. So instead we intercept
/// the Runtime.RuntimeMarshalManagedException event.
/// </summary>
internal class RuntimeMarshalManagedExceptionIntegration : ISdkIntegration
{
    private readonly IRuntime _runtime;
    private IHub? _hub;
    private SentryOptions? _options;

    internal RuntimeMarshalManagedExceptionIntegration(IRuntime? runtime = null)
        => _runtime = runtime ?? RuntimeAdapter.Instance;

    public void Register(IHub hub, SentryOptions options)
    {
        _hub = hub;
        _options = options;
        _runtime.MarshalManagedException += Handle;
    }

    // Internal for testability
    [SecurityCritical]
    internal void Handle(object? sender, MarshalManagedExceptionEventArgs e)
    {
        if (CocoaScope.IsConfiguring)
        {
            // Return it to CocoaScope.Configure: only Mono can unwind native frames, CoreCLR has to rethrow it as an NSException.
            e.ExceptionMode = _runtime.IsMono
                ? MarshalManagedExceptionMode.UnwindNativeCode
                : MarshalManagedExceptionMode.ThrowObjectiveCException;
            _options?.LogDebug("Managed exception escaped a native scope callback: {0}", e.Exception?.Message);
            return;
        }

        _options?.LogDebug("Runtime Marshal Managed Exception mode {0}", e.ExceptionMode.ToString("G"));

        if (e.Exception is { } ex)
        {
            try
            {
                ex.SetSentryMechanism(
                    "Runtime.MarshalManagedException",
                    "This exception was caught by the .NET Runtime Marshal Managed Exception global error handler. " +
                    "The application may have crashed as a result of this exception.",
                    handled: false);

                // Call the internal implementation, so that we still capture even if the hub has been disabled.
                _hub?.CaptureExceptionInternal(ex);
            }
            catch (Exception captureException)
            {
                _options?.LogError(captureException, "Failed to capture the marshaled managed exception.");
                return;
            }

            // This is likely a terminal exception so try to send the crash report before shutting down
            FlushBeforeTermination();

            // Under Mono, Disable/UnwindNativeCode call mono_raise_exception which can unwind into
            // a managed catch and never hit abort(). The thread-local ignore flag would then linger
            // and silently swallow an unrelated later SIGABRT on this thread, so skip arming it. See
            // https://github.com/dotnet/macios/blob/be8a2ca1057242f745ef58011a02ffe21326d180/runtime/runtime.m#L2215
            if (_runtime.IsMono && e.ExceptionMode is MarshalManagedExceptionMode.Disable
                                                   or MarshalManagedExceptionMode.UnwindNativeCode)
            {
                return;
            }

            e.ExceptionMode = MarshalManagedExceptionMode.Abort;

            // Otherwise the runtime will call abort() after we return — directly via
            // xamarin_assertion_message. Tell SentryCrash to ignore that SIGABRT so we don't emit a
            // duplicate native crash for an exception we've already captured. See
            // https://github.com/dotnet/macios/blob/be8a2ca1057242f745ef58011a02ffe21326d180/runtime/runtime.m#L2285
            const int SIGABRT = 6;
            _runtime.IgnoreNextSignal(SIGABRT);
        }
    }

    private void FlushBeforeTermination()
    {
        if (_hub is null || _options is null)
        {
            return;
        }

        try
        {
            // Under NativeAOT, an exception escaping a background thread arrives here after the thread has unwound
            // past its entry point, so .NET considers it dead. A blocking wait then throws ThreadStateException from
            // PortableThreadPool.NotifyThreadBlocked, so spin instead. See https://github.com/getsentry/sentry-dotnet/issues/6155
            var timeout = _options.FlushTimeout;
            var started = Stopwatch.GetTimestamp();
            var flush = _hub.FlushAsync(timeout);
            while (!flush.IsCompleted && Stopwatch.GetElapsedTime(started) < timeout)
            {
                Thread.SpinWait(1_000);
            }
        }
        catch (Exception flushException)
        {
            _options.LogError(flushException, "Failed to flush the marshaled managed exception.");
        }
    }
}
