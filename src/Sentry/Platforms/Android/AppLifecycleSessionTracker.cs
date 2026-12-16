using Android.App;
using Sentry.Extensibility;
using Sentry.JavaSdk.Android.Core;

namespace Sentry.Android;

internal sealed class AppLifecycleSessionTracker : IDisposable
{
    private readonly IHub _hub;
    private readonly SentryOptions _options;
    private readonly AndroidHandler _mainHandler = new(AndroidLooper.MainLooper!);
    private readonly Func<bool> _isInForeground;
    private volatile bool _disposed;

    internal AppLifecycleSessionTracker(IHub hub, SentryOptions options, Func<bool>? isInForeground = null)
    {
        _hub = hub;
        _options = options;
        _isInForeground = isInForeground ?? HasForegroundImportance;
        Listener = new AppStateListener(this);
    }

    internal AppState.IAppStateListener Listener { get; }

    public static AppLifecycleSessionTracker Start(IHub hub, SentryOptions options)
    {
        var tracker = new AppLifecycleSessionTracker(hub, options);
        tracker.RunOnMainThread(tracker.AddListener);
        return tracker;
    }

    internal void AddListener()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            AppState.Instance.AddAppStateListener(Listener);
        }
        catch (Exception e)
        {
            _options.LogError(e, "Failed to observe the app lifecycle for session tracking.");
        }

        StartSessionIfInForeground();
    }

    internal void RemoveListener()
    {
        try
        {
            AppState.Instance.RemoveAppStateListener(Listener);
        }
        catch (Exception e)
        {
            _options.LogError(e, "Failed to stop observing the app lifecycle.");
        }
    }

    internal void StartSessionIfInForeground()
    {
        if (_isInForeground() && !_hub.IsSessionActive)
        {
            _hub.StartSession();
        }
    }

    private bool HasForegroundImportance()
    {
        try
        {
            var processInfo = new ActivityManager.RunningAppProcessInfo();
            ActivityManager.GetMyMemoryState(processInfo);
            return processInfo.Importance == Importance.Foreground;
        }
        catch (Exception e)
        {
            _options.LogError(e, "Failed to read the process importance for session tracking.");
            return false;
        }
    }

    private void OnForeground()
    {
        if (_disposed)
        {
            return;
        }

        if (_hub.IsSessionActive)
        {
            _hub.ResumeSession();
        }
        else
        {
            _hub.StartSession();
        }
    }

    private void OnBackground()
    {
        if (_disposed || !_hub.IsSessionActive)
        {
            return;
        }

        _hub.PauseSession();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        RunOnMainThread(RemoveListener);
    }

    private void RunOnMainThread(Action action)
    {
        if (AndroidLooper.MyLooper() == AndroidLooper.MainLooper)
        {
            action();
        }
        else
        {
            _mainHandler.Post(action);
        }
    }

    private sealed class AppStateListener(AppLifecycleSessionTracker tracker) : JavaObject, AppState.IAppStateListener
    {
        public void OnForeground() => tracker.OnForeground();

        public void OnBackground() => tracker.OnBackground();
    }
}
