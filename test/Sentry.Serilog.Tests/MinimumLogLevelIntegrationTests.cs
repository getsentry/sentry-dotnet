#if NET6_0_OR_GREATER
#nullable enable
using Microsoft.Extensions.Configuration;

namespace Sentry.Serilog.Tests;

[Collection(nameof(SentrySdkCollection))]
public class MinimumLogLevelIntegrationTests
{
    [Theory]
    [InlineData("Warning", new[] { "Warning", "Error" })]
    [InlineData("Off", new string[0])]
    public void ReadFromConfiguration_MinimumLogLevel_FiltersLogs(string minimumLogLevel, string[] expected)
    {
        var settings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Serilog:Using:0"] = "Sentry.Serilog",
            ["Serilog:WriteTo:0:Name"] = "Sentry",
            ["Serilog:WriteTo:0:Args:minimumLogLevel"] = minimumLogLevel
        }).Build();

        var (logs, _, _) = Capture(configuration => configuration.ReadFrom.Configuration(settings));

        Assert.Equal(expected, logs);
    }

    [Fact]
    public void WriteToSentry_SignatureWithoutMinimumLogLevel_ForwardsArguments()
    {
        var (logs, breadcrumbs, events) = Capture(configuration => configuration.WriteTo.Sentry(
            LogEventLevel.Warning, LogEventLevel.Error, null, null, LogEventLevel.Warning, null));

        Assert.Equal(["Warning", "Error"], logs);
        Assert.Equal(["Error"], breadcrumbs);
        Assert.Equal(["Warning", "Error"], events);
    }

    private static (List<string> Logs, List<string?> Breadcrumbs, List<string?> Events) Capture(
        Action<LoggerConfiguration> configure)
    {
        var logs = new List<string>();
        var breadcrumbs = new List<string?>();
        var events = new List<string?>();
        using var sdk = SentrySdk.Init(options =>
        {
            options.Dsn = ValidDsn;
            options.Transport = new RecordingTransport();
            options.AutoSessionTracking = false;
            options.UseSerilog();
            options.SetBeforeBreadcrumb(breadcrumb =>
            {
                breadcrumbs.Add(breadcrumb.Message);
                return breadcrumb;
            });
            options.SetBeforeSend(evt =>
            {
                events.Add(evt.Message?.Formatted);
                return null;
            });
            options.SetBeforeSendLog(log =>
            {
                logs.Add(log.Message);
                return null;
            });
        });

        var configuration = new LoggerConfiguration();
        configure(configuration);
        using var logger = configuration.CreateLogger();

        logger.Information("Information");
        logger.Warning("Warning");
        logger.Error("Error");

        return (logs, breadcrumbs, events);
    }
}
#endif
