using Microsoft.Maui.LifecycleEvents;
using Sentry.Maui.Internal;
using Sentry.Maui.Tests.Mocks;

namespace Sentry.Maui.Linux.Tests;

public class SentryMauiLinuxOptionsExtensionsTests : IDisposable
{
    private readonly IPlatformApplication _previousPlatformApplication = IPlatformApplication.Current;
    private readonly IMauiEventsBinder _binder = Substitute.For<IMauiEventsBinder>();
    private readonly MockApplication _application = MockApplication.Create();

    public void Dispose()
    {
        IPlatformApplication.Current = _previousPlatformApplication;
        SentryMauiEventProcessor.InForeground = null;
    }

    [Fact]
    public void AddLinuxGtkIntegration_MauiApplicationCreated_BindsMauiEvents()
    {
        // Arrange
        using var app = BuildApp(o => o.AddLinuxGtkIntegration());

        // Act
        app.Services.GetRequiredService<ILifecycleEventService>()
            .InvokeEvents<GtkMauiApplicationCreated>(nameof(GtkMauiApplicationCreated), del => del(_application));

        // Assert
        _binder.Received(1).HandleApplicationEvents(_application);
    }

    [Fact]
    public void AddLinuxGtkIntegration_ApplicationShutdown_UnbindsMauiEventsAndLeavesForeground()
    {
        // Arrange
        SentryMauiEventProcessor.InForeground = true;
        using var app = BuildApp(o => o.AddLinuxGtkIntegration());

        // Act
        app.Services.GetRequiredService<ILifecycleEventService>()
            .InvokeEvents<GtkApplicationShutdown>(nameof(GtkApplicationShutdown), del => del(null!));

        // Assert
        _binder.Received(1).HandleApplicationEvents(_application, bind: false);
        SentryMauiEventProcessor.InForeground.Should().BeFalse();
    }

    [Fact]
    public void UseSentry_WithoutLinuxGtkIntegration_AddsNoGtkEvents()
    {
        // Arrange
        using var app = BuildApp(_ => { });

        // Act
        var service = app.Services.GetRequiredService<ILifecycleEventService>();

        // Assert
        service.ContainsEvent(nameof(GtkMauiApplicationCreated)).Should().BeFalse();
        service.ContainsEvent(nameof(GtkApplicationShutdown)).Should().BeFalse();
    }

    private MauiApp BuildApp(Action<SentryMauiOptions> configureOptions)
    {
        var builder = MauiApp.CreateBuilder();
        builder.Services.AddSingleton<IApplication>(_application);
        builder.Services.AddSingleton(_binder);
        builder.UseSentry(o =>
        {
            o.Dsn = ValidDsn;
            configureOptions(o);
        });
        var app = builder.Build();
        IPlatformApplication.Current = new PlatformApplication(_application, app.Services);
        return app;
    }

    private class PlatformApplication(IApplication application, IServiceProvider services) : IPlatformApplication
    {
        public IApplication Application { get; } = application;
        public IServiceProvider Services { get; } = services;
    }
}
