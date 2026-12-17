using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Sentry.Extensions.Logging;

namespace Sentry.AspNetCore.Tests;

// Calling both UseSentry and Logging.AddSentry is redundant, but reachable. Whichever registered the hub
// accessor first used to win, so calling AddSentry first left the SDK disabled.
[Collection(nameof(SentrySdkCollection))]
public class UseSentryWithLoggingAddSentryTests : IDisposable
{
    private readonly List<SentryEvent> _events = new();
    private readonly List<SentryLog> _logs = new();
    private readonly InMemoryDiagnosticLogger _diagnosticLogger = new();

    public void Dispose() => SentrySdk.Close();

    private WebApplication Build(bool useSentryFirst, bool enableLogs = false, string dsn = ValidDsn)
    {
        var builder = WebApplication.CreateBuilder();

        if (useSentryFirst)
        {
            UseSentry(builder, enableLogs, dsn);
            builder.Logging.AddSentry();
        }
        else
        {
            builder.Logging.AddSentry();
            UseSentry(builder, enableLogs, dsn);
        }

        return builder.Build();
    }

    private WebApplication BuildWithProvidersCleared(
        Action<SentryLoggingOptions> configureLogging = null,
        bool loggingAddSentry = true)
    {
        var builder = WebApplication.CreateBuilder();

        UseSentry(builder);
        builder.Logging.ClearProviders();
        if (loggingAddSentry)
        {
            builder.Logging.AddSentry(configureLogging);
        }

        return builder.Build();
    }

    private void UseSentry(WebApplicationBuilder builder, bool enableLogs = false, string dsn = ValidDsn)
        => builder.WebHost.UseTestServer().UseSentry((SentryAspNetCoreOptions options) => Configure(options, enableLogs, dsn));

    private void Configure(SentryAspNetCoreOptions options, bool enableLogs = false, string dsn = ValidDsn)
    {
        options.Dsn = dsn;
        options.BackgroundWorker = Substitute.For<IBackgroundWorker>();
        options.AutoSessionTracking = false;
        options.InitNativeSdks = false;
        options.Debug = true;
        options.DiagnosticLogger = _diagnosticLogger;
        options.EnableLogs = enableLogs;
        options.SetBeforeSend((e, _) =>
        {
            _events.Add(e);
            return null;
        });
        options.SetBeforeSendLog(log =>
        {
            _logs.Add(log);
            return null;
        });
    }

    private static ILogger CreateLogger(WebApplication app)
        => app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("test_category");

    private IEnumerable<InMemoryDiagnosticLogger.Entry> LoggerProvidersRemovedWarnings()
        => _diagnosticLogger.Entries.Where(entry =>
            entry.Level == SentryLevel.Warning && entry.Message == SentryLoggingOptions.HostLoggerProvidersRemoved);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UseSentry_WithLoggingAddSentry_InitializesSdk(bool useSentryFirst)
    {
        using var app = Build(useSentryFirst);

        Assert.True(app.Services.GetRequiredService<IHub>().IsEnabled);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UseSentry_WithLoggingAddSentry_CapturesEventAndBreadcrumbOnce(bool useSentryFirst)
    {
        using var app = Build(useSentryFirst);
        var logger = CreateLogger(app);

        logger.LogInformation("breadcrumb");
        logger.LogError("event");

        _events.Should().ContainSingle()
            .Which.Breadcrumbs.Should().ContainSingle(b => b.Message == "breadcrumb");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UseSentry_WithLoggingAddSentryAndEnableLogs_SendsLogOnce(bool useSentryFirst)
    {
        using var app = Build(useSentryFirst, enableLogs: true);

        CreateLogger(app).LogWarning("log");

        _logs.Should().ContainSingle();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UseSentry_WithLoggingAddSentry_WarnsCallIsRedundant(bool useSentryFirst)
    {
        using var app = Build(useSentryFirst);

        _ = app.Services.GetRequiredService<ILoggerFactory>();

        _diagnosticLogger.Entries.Should().ContainSingle(e =>
            e.Level == SentryLevel.Warning && e.Message == SentryLoggingOptions.RedundantWithHostIntegration);
    }

    [Fact]
    public void UseSentry_ClearProvidersThenLoggingAddSentry_CapturesEventAndBreadcrumbOnce()
    {
        using var app = BuildWithProvidersCleared();
        var logger = CreateLogger(app);

        logger.LogInformation("breadcrumb");
        logger.LogError("event");

        _events.Should().ContainSingle()
            .Which.Breadcrumbs.Should().ContainSingle(b => b.Message == "breadcrumb");
    }

    [Fact]
    public void UseSentry_ClearProvidersThenLoggingAddSentry_IgnoresErrorsLoggedByExceptionHandler()
    {
        using var app = BuildWithProvidersCleared();
        _ = app.Services.GetRequiredService<IHub>();
        var exceptionHandlerLogger = app.Services.GetRequiredService<ILoggerFactory>()
            .CreateLogger("Microsoft.AspNetCore.Diagnostics.ExceptionHandlerMiddleware");

        exceptionHandlerLogger.LogError(new InvalidOperationException(), "handled by UseExceptionHandler");
        CreateLogger(app).LogError("logged by the app");

        _events.Should().ContainSingle().Which.Message!.Formatted.Should().Be("logged by the app");
    }

    [Fact]
    public async Task UseSentry_ClearProvidersThenLoggingAddSentry_DoesNotWarn()
    {
        await using var app = BuildWithProvidersCleared();

        await app.StartAsync();

        _diagnosticLogger.Entries.Should().NotContain(e =>
            e.Message == SentryLoggingOptions.RedundantWithHostIntegration
            || e.Message == SentryLoggingOptions.OptionsIgnoredWithHostIntegration
            || e.Message == SentryLoggingOptions.HostLoggerProvidersRemoved);
        await app.StopAsync();
    }

    [Fact]
    public async Task UseSentry_ClearProvidersWithoutLoggingAddSentry_WarnsLoggerProvidersRemoved()
    {
        await using var app = BuildWithProvidersCleared(loggingAddSentry: false);

        await app.StartAsync();

        LoggerProvidersRemovedWarnings().Should().ContainSingle();
        await app.StopAsync();
    }

    [Fact]
    public async Task UseSentry_LoggerProvidersKept_DoesNotWarnLoggerProvidersRemoved()
    {
        var builder = WebApplication.CreateBuilder();
        UseSentry(builder);
        await using var app = builder.Build();

        await app.StartAsync();

        LoggerProvidersRemovedWarnings().Should().BeEmpty();
        await app.StopAsync();
    }

    [Fact]
    public void UseSentry_ClearProvidersThenLoggingAddSentryWithOptions_WarnsOptionsAreIgnored()
    {
        using var app = BuildWithProvidersCleared(options => options.MinimumEventLevel = LogLevel.Warning);

        _ = app.Services.GetRequiredService<ILoggerFactory>();

        _diagnosticLogger.Entries.Should().ContainSingle(e =>
            e.Level == SentryLevel.Warning && e.Message == SentryLoggingOptions.OptionsIgnoredWithHostIntegration);
    }

    [Fact]
    public void WebHostBuilderUseSentry_ClearProvidersInStartupThenLoggingAddSentry_CapturesEventOnce()
    {
        // The legacy WebHostBuilder copies the services before Startup.ConfigureServices runs; the generic host doesn't
#pragma warning disable ASPDEPR004, ASPDEPR008
        using var server = new TestServer(new WebHostBuilder()
            .UseSentry((SentryAspNetCoreOptions options) => Configure(options))
            .UseStartup<ClearProvidersThenLoggingAddSentryStartup>());
#pragma warning restore ASPDEPR004, ASPDEPR008

        server.Services.GetRequiredService<ILoggerFactory>().CreateLogger("test_category").LogError("event");

        _events.Should().ContainSingle();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UseSentry_WithLoggingAddSentryAndSdkDisabled_CreatesLogger(bool useSentryFirst)
    {
        using var app = Build(useSentryFirst, dsn: SentryConstants.DisableSdkDsnValue);

        var createLogger = () => CreateLogger(app);

        createLogger.Should().NotThrow();
    }

    private sealed class ClearProvidersThenLoggingAddSentryStartup
    {
        public void ConfigureServices(IServiceCollection services)
            => services.AddLogging(logging => logging.ClearProviders().AddSentry());

        public void Configure(IApplicationBuilder app)
        {
        }
    }
}
