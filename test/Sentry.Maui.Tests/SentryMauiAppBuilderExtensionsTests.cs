using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Sentry.Internal.Http;
using Sentry.Maui.Internal;
using Sentry.Reflection;
using MauiConstants = Sentry.Maui.Internal.Constants;

namespace Sentry.Maui.Tests;

[Collection(nameof(SentrySdkCollection))]
public partial class SentryMauiAppBuilderExtensionsTests
{
    private class Fixture
    {
        public MauiAppBuilder Builder { get; }

        public Fixture()
        {
            var builder = MauiApp.CreateBuilder();
            builder.Services.AddSingleton(Substitute.For<IApplication>());

            builder.Services.Configure<SentryMauiOptions>(options =>
            {
                options.Transport = Substitute.For<ITransport>();
                options.Dsn = ValidDsn;
                options.AutoSessionTracking = false;
                options.InitNativeSdks = false;
            });

            Builder = builder;
        }
    }

    private readonly Fixture _fixture = new();

    [Fact]
    public void UseSentry_RegistersEventProcessorOnlyOnce()
    {
        // Arrange
        var builder = _fixture.Builder;
        builder.Services.Configure<SentryMauiOptions>(options =>
        {
            options.Dsn = ValidDsn;
        });

        // Act
        using var app = builder.UseSentry().Build();

        // Assert
        var options = app.Services.GetRequiredService<IOptions<SentryMauiOptions>>().Value;
        options.EventProcessors.Should().ContainSingle(t => t.Type == typeof(SentryMauiEventProcessor));
    }

    [Fact]
    public void CanUseSentry_WithConfigurationOnly()
    {
        // Arrange
        var builder = _fixture.Builder;
        builder.Services.Configure<SentryMauiOptions>(options =>
        {
            options.Dsn = ValidDsn;
        });

        // Act
        var chainedBuilder = builder.UseSentry();

        using var app = builder.Build();
        var options = app.Services.GetRequiredService<IOptions<SentryMauiOptions>>().Value;
        var hub = app.Services.GetRequiredService<IHub>();

        // Assert
        Assert.Same(builder, chainedBuilder);
        Assert.True(hub.IsEnabled);
        Assert.Equal(ValidDsn, options.Dsn);
        Assert.False(options.Debug);
    }

    [Fact]
    public void CanUseSentry_WithDsnStringOnly()
    {
        // Arrange
        var builder = _fixture.Builder;

        // Act
        var chainedBuilder = builder.UseSentry(ValidDsn);

        using var app = builder.Build();
        var options = app.Services.GetRequiredService<IOptions<SentryMauiOptions>>().Value;
        var hub = app.Services.GetRequiredService<IHub>();

        // Assert
        Assert.Same(builder, chainedBuilder);
        Assert.True(hub.IsEnabled);
        Assert.Equal(ValidDsn, options.Dsn);
        Assert.False(options.Debug);
    }

    [Fact]
    public void CanUseSentry_WithOptionsOnly()
    {
        // Arrange
        var builder = _fixture.Builder;

        // Act
        var chainedBuilder = builder.UseSentry(options =>
        {
            options.Dsn = ValidDsn;
        });

        using var app = builder.Build();
        var options = app.Services.GetRequiredService<IOptions<SentryMauiOptions>>().Value;
        var hub = app.Services.GetRequiredService<IHub>();

        // Assert
        Assert.Same(builder, chainedBuilder);
        Assert.True(hub.IsEnabled);
        Assert.Equal(ValidDsn, options.Dsn);
        Assert.False(options.Debug);
    }

    [Fact]
    public void CanUseSentry_WithConfigurationAndOptions()
    {
        // Arrange
        var builder = _fixture.Builder;
        builder.Services.Configure<SentryMauiOptions>(options =>
        {
            options.Dsn = ValidDsn;
        });

        // Act
        var chainedBuilder = builder.UseSentry(options =>
        {
            options.Release = "test";
        });

        using var app = builder.Build();
        var options = app.Services.GetRequiredService<IOptions<SentryMauiOptions>>().Value;
        var hub = app.Services.GetRequiredService<IHub>();

        // Assert
        Assert.Same(builder, chainedBuilder);
        Assert.True(hub.IsEnabled);
        Assert.Equal(ValidDsn, options.Dsn);
        Assert.Equal("test", options.Release);
    }

    [Fact]
    public void UseSentry_SetInConfigurationAndCallback_CallbackWins()
    {
        // Arrange
        var builder = _fixture.Builder;
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string>
        {
            ["Sentry:Release"] = "from-configuration"
        });

        // Act
        builder.UseSentry(options => options.Release = "from-code");

        using var app = builder.Build();
        var options = app.Services.GetRequiredService<IOptions<SentryMauiOptions>>().Value;

        // Assert
        options.Release.Should().Be("from-code");
    }

    [Fact]
    public void UseSentry_SetInConfigurationOnly_ConfigurationApplies()
    {
        // Arrange
        var builder = _fixture.Builder;
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string>
        {
            ["Sentry:Environment"] = "from-configuration"
        });

        // Act
        builder.UseSentry(options => options.Release = "from-code");

        using var app = builder.Build();
        var options = app.Services.GetRequiredService<IOptions<SentryMauiOptions>>().Value;

        // Assert
        options.Environment.Should().Be("from-configuration");
    }

    [Fact]
    public void UseSentry_EnablesGlobalMode()
    {
        // Arrange
        var builder = _fixture.Builder;

        // Act
        _ = builder.UseSentry(ValidDsn);

        using var app = builder.Build();
        var options = app.Services.GetRequiredService<IOptions<SentryMauiOptions>>().Value;

        // Assert
        Assert.True(options.IsGlobalModeEnabled);
    }

    [Fact]
    public void UseSentry_SetsMauiSdkNameAndVersion()
    {
        // Arrange
        SentryEvent @event = null;
        var builder = _fixture.Builder
            .UseSentry(options =>
            {
                options.Dsn = ValidDsn;
                options.SetBeforeSend((e, _) =>
                    {
                        // capture the event
                        @event = e;

                        // but don't actually send it
                        return null;
                    }
                );
            });

        // Act
        using var app = builder.Build();
        var client = app.Services.GetRequiredService<ISentryClient>();
        client.CaptureMessage("test");

        // Assert
        Assert.NotNull(@event);
        Assert.Equal(MauiConstants.SdkName, @event.Sdk.Name);
        Assert.Equal(typeof(SentryMauiOptions).Assembly.GetNameAndVersion().Version, @event.Sdk.Version);
    }

    [Fact]
    public void UseSentry_ConfigureScope_AppliedWhenSdkInitialized()
    {
        // Arrange
        SentryEvent @event = null;
        var builder = _fixture.Builder
            .UseSentry(options =>
            {
                options.ConfigureScope(scope => scope.SetTag("configured", "at-init"));
                options.SetBeforeSend((e, _) =>
                {
                    @event = e;
                    return null;
                });
            });

        // Act
        using var app = builder.Build();
        var client = app.Services.GetRequiredService<ISentryClient>();
        client.CaptureMessage("test");

        // Assert
        Assert.NotNull(@event);
        Assert.Equal("at-init", @event.Tags["configured"]);
    }

    [Fact]
    public void UseSentry_EnablesHub()
    {
        // Arrange
        var builder = _fixture.Builder.UseSentry(ValidDsn);

        // Act
        using var app = builder.Build();
        var hub = app.Services.GetRequiredService<IHub>();

        // Assert
        Assert.True(hub.IsEnabled);
    }

    [Fact]
    public void UseSentry_AppDispose_DisposesHub()
    {
        // Note: It's crucial to dispose the hub when the app disposes, so that we flush events from the
        //       queue in the BackgroundWorker.  The app container will dispose any services registered
        //       that implement IDisposable.

        // Arrange
        var builder = _fixture.Builder.UseSentry(ValidDsn);

        // Act
        IHub hub;
        using (var app = builder.Build())
        {
            hub = app.Services.GetRequiredService<IHub>();
        }

        // Assert
        // Note, the hub is disabled when disposed.  We ensure it's first enabled in the previous test.
        Assert.False(hub.IsEnabled);
    }

    [Fact]
    public void UseSentry_WithCaching_Default()
    {
        // Arrange
        var builder = _fixture.Builder;

        // Act
        builder.UseSentry();

        using var app = builder.Build();
        var options = app.Services.GetRequiredService<IOptions<SentryMauiOptions>>().Value;

        // Assert
#if PLATFORM_NEUTRAL
        Assert.Null(options.CacheDirectoryPath);
        Assert.IsNotType<CachingTransport>(options.Transport);
#else
        var expectedPath = Microsoft.Maui.Storage.FileSystem.CacheDirectory;
        Assert.Equal(expectedPath, options.CacheDirectoryPath);
        Assert.IsType<CachingTransport>(options.Transport);
#endif
    }

    [Fact]
    public void UseSentry_WithCaching_CanChangeCacheDirectoryPath()
    {
        // Arrange
        var builder = _fixture.Builder;
        using var cacheDirectory = new TempDirectory();
        var cachePath = cacheDirectory.Path;

        // Act
        builder.UseSentry(options =>
        {
            options.CacheDirectoryPath = cachePath;
        });

        using var app = builder.Build();
        var options = app.Services.GetRequiredService<IOptions<SentryMauiOptions>>().Value;

        // Assert
        Assert.Equal(cachePath, options.CacheDirectoryPath);
    }

    [Fact]
    public void UseSentry_CreateElementEventsBreadcrumbsSetInCode_IsNotOverwritten()
    {
        // Arrange
        var builder = _fixture.Builder;
        builder.Services.Configure<SentryMauiOptions>(options =>
        {
            options.CreateElementEventsBreadcrumbs = true;
        });

        // Act
        using var app = builder.UseSentry().Build();
        var options = app.Services.GetRequiredService<IOptions<SentryMauiOptions>>().Value;

        // Assert
        Assert.True(options.CreateElementEventsBreadcrumbs);
    }

    [Fact]
    public void UseSentry_DebugFalse_LoggerLeftDefault()
    {
        // Arrange
        var builder = _fixture.Builder;

        // Act
        builder.UseSentry(options =>
        {
            options.Debug = false;
            options.Dsn = ValidDsn;
        });

        using var app = builder.Build();
        var options = app.Services.GetRequiredService<IOptions<SentryMauiOptions>>().Value;

        // Assert
        options.DiagnosticLogger.Should().BeNull();
    }

    [Fact]
    public void UseSentry_DebugTrue_ConsoleAndTracingDiagnosticsLogger()
    {
        // Arrange
        var builder = _fixture.Builder;

        // Act
        builder.UseSentry(options =>
        {
            options.Debug = true;
            options.Dsn = ValidDsn;
        });

        using var app = builder.Build();
        var options = app.Services.GetRequiredService<IOptions<SentryMauiOptions>>().Value;

        // Assert
        options.DiagnosticLogger.Should().BeOfType<ConsoleAndTraceDiagnosticLogger>();
    }

    [Fact]
    public void UseSentry_DebugTrueInConfiguration_ConsoleAndTracingDiagnosticsLogger()
    {
        // Arrange
        var builder = _fixture.Builder;
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string>
        {
            ["Sentry:Debug"] = "true"
        });

        // Act
        builder.UseSentry(ValidDsn);

        using var app = builder.Build();
        var options = app.Services.GetRequiredService<IOptions<SentryMauiOptions>>().Value;

        // Assert
        options.DiagnosticLogger.Should().BeOfType<ConsoleAndTraceDiagnosticLogger>();
    }

    [Fact]
    public void UseSentry_DebugTrue_CustomDiagnosticsLogger()
    {
        // Arrange
        var builder = _fixture.Builder;

        // Act
        builder.UseSentry(options =>
        {
            options.Debug = true;
            options.Dsn = ValidDsn;
            options.DiagnosticLogger = new TraceDiagnosticLogger(SentryLevel.Fatal);
        });

        using var app = builder.Build();
        var options = app.Services.GetRequiredService<IOptions<SentryMauiOptions>>().Value;

        // Assert
        options.DiagnosticLogger.Should().BeOfType<TraceDiagnosticLogger>();
    }

    [Fact]
    public void UseSentry_Logging_AddLoggerProviders()
    {
        // Arrange
        var builder = _fixture.Builder;

        // Act
        builder.UseSentry();

        using var serviceProvider = builder.Services.BuildServiceProvider();
        var providers = serviceProvider.GetRequiredService<IEnumerable<ILoggerProvider>>().ToArray();

        // Assert
        providers.Should().HaveCount(2);
        providers[0].Should().BeOfType<SentryMauiLoggerProvider>();
        providers[1].Should().BeOfType<SentryMauiStructuredLoggerProvider>();
    }

    [Fact]
    public void UseSentry_WithLoggingAddSentry_LoggingAddSentryProvidersDisabled()
    {
        // Arrange
        var builder = _fixture.Builder;

        // Act
        builder.Logging.AddSentry();
        builder.UseSentry();

        using var serviceProvider = builder.Services.BuildServiceProvider();
        var providers = serviceProvider.GetRequiredService<IEnumerable<ILoggerProvider>>();

        // Assert
        providers.Select(p => p.GetType()).Should().Equal(
            typeof(NullLoggerProvider),
            typeof(NullLoggerProvider),
            typeof(SentryMauiLoggerProvider),
            typeof(SentryMauiStructuredLoggerProvider));
    }

    [Fact]
    public void UseSentry_Logging_AddLoggerFilterRules()
    {
        // Arrange
        var builder = _fixture.Builder;

        // Act
        builder.UseSentry();

        using var serviceProvider = builder.Services.BuildServiceProvider();
        var loggerFilterOptions = serviceProvider.GetRequiredService<IOptions<LoggerFilterOptions>>().Value;

        // Assert
        loggerFilterOptions.Rules.Should().HaveCount(2);
        var one = loggerFilterOptions.Rules[0];
        var two = loggerFilterOptions.Rules[1];

        one.ProviderName.Should().Be(typeof(SentryMauiLoggerProvider).FullName);
        one.CategoryName.Should().BeNull();
        one.LogLevel.Should().BeNull();
        one.Filter.Should().NotBeNull();
        one.Filter!.Invoke(null, null, LogLevel.None).Should().BeTrue();
        one.Filter.Invoke("", "", LogLevel.None).Should().BeTrue();
        one.Filter.Invoke("type", "category", LogLevel.None).Should().BeTrue();

        two.ProviderName.Should().Be(typeof(SentryMauiStructuredLoggerProvider).FullName);
        two.CategoryName.Should().Be(typeof(ISentryClient).FullName);
        two.LogLevel.Should().Be(LogLevel.None);
        two.Filter.Should().BeNull();
    }

#if ANDROID || __IOS__
    [Fact]
    public void UseSentry_NativeSdk_AddsDeviceAttributesToLogs()
    {
        SentryLog captured = null;
        var builder = _fixture.Builder.UseSentry(options =>
        {
            options.InitNativeSdks = true;
            options.SetBeforeSendLog(log =>
            {
                captured = log;
                return null;
            });
        });
        using var app = builder.Build();

        app.Services.GetRequiredService<IHub>().Logger.LogInfo("message");

        captured.Should().NotBeNull();
        foreach (var key in new[] { "os.name", "os.version", "device.brand", "device.model", "device.family" })
        {
            captured.TryGetAttribute(key, out _).Should().BeTrue(key);
        }
    }
#endif
}
