#if ANDROID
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
    public void Listener_OnBackground_PausesSession()
    {
        // Arrange
        using var sut = new AppLifecycleSessionTracker(_hub, new SentryOptions());

        // Act
        sut.Listener.OnBackground();

        // Assert
        _hub.Received(1).PauseSession();
        _hub.DidNotReceive().ResumeSession();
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
    public void AddListener_AppState_HasListener()
    {
        // Arrange
        using var sut = new AppLifecycleSessionTracker(_hub, new SentryOptions(), () => false);

        try
        {
            // Act
            sut.AddListener();

            // Assert
            AppState.Instance.GetLifecycleObserver()!.Listeners.Should().Contain(sut.Listener);
        }
        finally
        {
            sut.RemoveListener();
        }
    }

    [Fact]
    public void RemoveListener_AppState_NoLongerHasListener()
    {
        // Arrange
        using var sut = new AppLifecycleSessionTracker(_hub, new SentryOptions(), () => false);
        sut.AddListener();

        // Act
        sut.RemoveListener();

        // Assert
        AppState.Instance.GetLifecycleObserver()!.Listeners.Should().NotContain(sut.Listener);
    }
}
#endif
