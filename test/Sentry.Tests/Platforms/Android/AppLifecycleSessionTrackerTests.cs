#if ANDROID
using Android.OS;
using Android.Runtime;
using Sentry.Android;
using Sentry.JavaSdk.Android.Core;

namespace Sentry.Tests.Platforms.Android;

[Collection(nameof(SentrySdkCollection))]
public class AppLifecycleSessionTrackerTests
{
    private readonly IHub _hub = Substitute.For<IHub>();

    [Fact]
    public void StartSessionIfInForeground_InForegroundWithoutSession_StartsSession()
    {
        // Arrange
        _hub.IsSessionActive.Returns(false);
        using var sut = new AppLifecycleSessionTracker(_hub, new SentryOptions(), () => true);

        // Act
        sut.StartSessionIfInForeground();

        // Assert
        _hub.Received(1).StartSession();
    }

    [Fact]
    public void StartSessionIfInForeground_InForegroundWithActiveSession_DoesNotStartSession()
    {
        // Arrange
        _hub.IsSessionActive.Returns(true);
        using var sut = new AppLifecycleSessionTracker(_hub, new SentryOptions(), () => true);

        // Act
        sut.StartSessionIfInForeground();

        // Assert
        _hub.DidNotReceive().StartSession();
    }

    [Fact]
    public void StartSessionIfInForeground_InBackground_DoesNotStartSession()
    {
        // Arrange
        _hub.IsSessionActive.Returns(false);
        using var sut = new AppLifecycleSessionTracker(_hub, new SentryOptions(), () => false);

        // Act
        sut.StartSessionIfInForeground();

        // Assert
        _hub.DidNotReceive().StartSession();
    }

    [Fact]
    public void Listener_OnBackgroundWithActiveSession_PausesSession()
    {
        // Arrange
        _hub.IsSessionActive.Returns(true);
        using var sut = new AppLifecycleSessionTracker(_hub, new SentryOptions());

        // Act
        sut.Listener.OnBackground();

        // Assert
        _hub.Received(1).PauseSession();
        _hub.DidNotReceive().ResumeSession();
    }

    [Fact]
    public void Listener_OnBackgroundWithoutSession_DoesNotPauseSession()
    {
        // Arrange
        _hub.IsSessionActive.Returns(false);
        using var sut = new AppLifecycleSessionTracker(_hub, new SentryOptions());

        // Act
        sut.Listener.OnBackground();

        // Assert
        _hub.DidNotReceive().PauseSession();
    }

    [Fact]
    public void Listener_OnForegroundWithActiveSession_ResumesSession()
    {
        // Arrange
        _hub.IsSessionActive.Returns(true);
        using var sut = new AppLifecycleSessionTracker(_hub, new SentryOptions());

        // Act
        sut.Listener.OnForeground();

        // Assert
        _hub.Received(1).ResumeSession();
        _hub.DidNotReceive().StartSession();
        _hub.DidNotReceive().PauseSession();
    }

    [Fact]
    public void Listener_OnForegroundWithoutSession_StartsSession()
    {
        // Arrange
        _hub.IsSessionActive.Returns(false);
        using var sut = new AppLifecycleSessionTracker(_hub, new SentryOptions());

        // Act
        sut.Listener.OnForeground();

        // Assert
        _hub.Received(1).StartSession();
        _hub.DidNotReceive().ResumeSession();
    }

    [Fact]
    public void Listener_Disposed_DoesNothing()
    {
        // Arrange
        _hub.IsSessionActive.Returns(true);
        var sut = new AppLifecycleSessionTracker(_hub, new SentryOptions());
        sut.Dispose();

        // Act
        sut.Listener.OnBackground();
        sut.Listener.OnForeground();

        // Assert
        _hub.DidNotReceive().PauseSession();
        _hub.DidNotReceive().ResumeSession();
        _hub.DidNotReceive().StartSession();
    }

    [Fact]
    public void Listener_OnBackgroundCalledFromJava_PausesSession()
    {
        // Arrange
        _hub.IsSessionActive.Returns(true);
        using var sut = new AppLifecycleSessionTracker(_hub, new SentryOptions());
        var listenerClass = JNIEnv.FindClass("io/sentry/android/core/AppState$AppStateListener");
        var onBackground = JNIEnv.GetMethodID(listenerClass, "onBackground", "()V");
        JNIEnv.DeleteGlobalRef(listenerClass);

        // Act
        JNIEnv.CallVoidMethod(sut.Listener.Handle, onBackground);

        // Assert
        _hub.Received(1).PauseSession();
    }

    [Fact]
    public void AddListener_AppState_HasListener()
    {
        // Arrange
        using var sut = new AppLifecycleSessionTracker(_hub, new SentryOptions(), () => false);

        try
        {
            // Act
            sut.AddListener();

            // Assert
            AppStateListeners().Should().Contain(sut.Listener);
        }
        finally
        {
            sut.RemoveListener();
        }
    }

    [Fact]
    public void AddListener_InForegroundWithoutSession_StartsSession()
    {
        // Arrange
        var checkedForeground = false;
        using var sut = new AppLifecycleSessionTracker(_hub, new SentryOptions(), () => checkedForeground = true);

        try
        {
            // Act
            sut.AddListener();

            // Assert
            checkedForeground.Should().BeTrue();
            _hub.Received().StartSession();
        }
        finally
        {
            sut.RemoveListener();
        }
    }

    [Fact]
    public void AddListener_Disposed_DoesNothing()
    {
        // Arrange
        var checkedForeground = false;
        var sut = new AppLifecycleSessionTracker(_hub, new SentryOptions(), () => checkedForeground = true);
        sut.Dispose();

        // Act
        sut.AddListener();

        // Assert
        checkedForeground.Should().BeFalse();
        AppStateListeners().Should().NotContain(sut.Listener);
        _hub.DidNotReceive().StartSession();
    }

    [Fact]
    public void RemoveListener_AppState_NoLongerHasListener()
    {
        // Arrange
        using var sut = new AppLifecycleSessionTracker(_hub, new SentryOptions(), () => false);
        sut.AddListener();
        AppStateListeners().Should().Contain(sut.Listener);

        // Act
        sut.RemoveListener();

        // Assert
        AppStateListeners().Should().NotContain(sut.Listener);
    }

    [Fact]
    public async Task Start_AppState_HasListener()
    {
        // Act
        using var sut = AppLifecycleSessionTracker.Start(_hub, new SentryOptions());
        await MainThreadIdle();

        // Assert
        AppStateListeners().Should().Contain(sut.Listener);
    }

    [Fact]
    public async Task Dispose_AppState_NoLongerHasListener()
    {
        // Arrange
        var sut = new AppLifecycleSessionTracker(_hub, new SentryOptions(), () => false);
        sut.AddListener();
        AppStateListeners().Should().Contain(sut.Listener);

        // Act
        sut.Dispose();
        await MainThreadIdle();

        // Assert
        AppStateListeners().Should().NotContain(sut.Listener);
    }

    [Fact]
    public async Task SentrySdkInit_CalledTwiceOnMainThread_NewHubListensToAppState()
    {
        // Arrange
        static void Configure(SentryOptions options)
        {
            options.Dsn = ValidDsn;
            options.AutoSessionTracking = true;
        }

        try
        {
            // Act
            await OnMainThread(() =>
            {
                SentrySdk.Init(Configure);
                SentrySdk.Init(Configure);
            });

            // Assert
            AppStateListeners().Count(IsTrackerListener).Should().Be(1);
        }
        finally
        {
            SentrySdk.Close();
            JavaSdk.Sentry.Close();
        }
    }

    private static IList<AppState.IAppStateListener> AppStateListeners() =>
        AppState.Instance.GetLifecycleObserver()?.Listeners ?? [];

    private static bool IsTrackerListener(AppState.IAppStateListener listener) =>
        listener.GetType().DeclaringType == typeof(AppLifecycleSessionTracker);

    private static Task MainThreadIdle() => OnMainThread(() => { });

    private static Task OnMainThread(Action action)
    {
        var done = new TaskCompletionSource();
        new Handler(Looper.MainLooper!).Post(() =>
        {
            try
            {
                action();
                done.SetResult();
            }
            catch (Exception e)
            {
                done.SetException(e);
            }
        });
        return done.Task;
    }
}
#endif
