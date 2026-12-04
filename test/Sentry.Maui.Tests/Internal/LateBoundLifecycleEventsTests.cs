using Microsoft.Maui.LifecycleEvents;
using Sentry.Maui.Internal;

namespace Sentry.Maui.Tests.Internal;

// Stand-ins for lifecycle events declared by platforms Sentry.Maui doesn't reference
public delegate void FakePlatformApplicationCreated(IApplication application);
public delegate void FakePlatformShutdown(string platformApplication);

public class LateBoundLifecycleEventsTests
{
    private static IApplication CreatedWith;
    private static object ShutdownWith;

    private static void OnApplicationCreated(IApplication application) => CreatedWith = application;

    private static void OnShutdown(object platformApplication) => ShutdownWith = platformApplication;

    [Fact]
    public void AddLateBoundEvent_PlatformEventInvoked_CallsHandler()
    {
        // Arrange
        var application = Substitute.For<IApplication>();
        using var app = BuildApp(events => events.AddLateBoundEvent(
            typeof(FakePlatformApplicationCreated), typeof(LateBoundLifecycleEventsTests), nameof(OnApplicationCreated)));

        // Act
        app.Services.GetRequiredService<ILifecycleEventService>()
            .InvokeEvents<FakePlatformApplicationCreated>(nameof(FakePlatformApplicationCreated), del => del(application));

        // Assert
        CreatedWith.Should().BeSameAs(application);
    }

    [Fact]
    public void AddLateBoundEvent_HandlerTakesBaseType_CallsHandler()
    {
        // Arrange
        using var app = BuildApp(events => events.AddLateBoundEvent(
            typeof(FakePlatformShutdown), typeof(LateBoundLifecycleEventsTests), nameof(OnShutdown)));

        // Act
        app.Services.GetRequiredService<ILifecycleEventService>()
            .InvokeEvents<FakePlatformShutdown>(nameof(FakePlatformShutdown), del => del("platform application"));

        // Assert
        ShutdownWith.Should().Be("platform application");
    }

    [Fact]
    public void AddLateBoundEvent_PlatformNotInApp_AddsNoEvent()
    {
        // Arrange
        using var app = BuildApp(events => events.AddLateBoundEvent(
            null, typeof(LateBoundLifecycleEventsTests), nameof(OnApplicationCreated)));

        // Act
        var service = app.Services.GetRequiredService<ILifecycleEventService>();

        // Assert
        service.ContainsEvent(nameof(FakePlatformApplicationCreated)).Should().BeFalse();
    }

    private static MauiApp BuildApp(Action<ILifecycleBuilder> configure)
    {
        var builder = MauiApp.CreateBuilder();
        builder.ConfigureLifecycleEvents(configure);
        return builder.Build();
    }
}
