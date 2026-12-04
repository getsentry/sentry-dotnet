using Hangfire;
using Sentry.Extensibility;

namespace Sentry.Hangfire;

/// <summary>
/// Hangfire Extensions for <see cref="GlobalConfigurationExtensions"/>.
/// </summary>
public static class GlobalConfigurationExtensions
{
    /// <summary>
    /// Uses Sentry
    /// </summary>
    /// <param name="configuration"></param>
    /// <returns></returns>
    public static IGlobalConfiguration UseSentry(this IGlobalConfiguration configuration)
    {
        SentryJobScopeCloser.AddTo(GlobalJobFilters.Filters, new SentryServerFilter());
        return configuration;
    }

    /// <summary>
    /// Adds the Sentry filter that captures check-ins for jobs marked with <see cref="SentryMonitorSlugAttribute"/>,
    /// or for every recurring job when <see cref="SentryHangfireOptions.MonitorAllRecurringJobs"/> is enabled.
    /// </summary>
    /// <param name="configuration">The Hangfire configuration.</param>
    /// <param name="configureOptions">Configures the Sentry Hangfire integration.</param>
    /// <returns>The Hangfire configuration.</returns>
    public static IGlobalConfiguration UseSentry(this IGlobalConfiguration configuration, Action<SentryHangfireOptions> configureOptions)
    {
        if (configureOptions is null)
        {
            throw new ArgumentNullException(nameof(configureOptions));
        }

        var options = new SentryHangfireOptions();
        configureOptions(options);
        SentryJobScopeCloser.AddTo(GlobalJobFilters.Filters, new SentryServerFilter(null, null, options));
        return configuration;
    }

    /// <summary>
    /// For testing
    /// </summary>
    /// <param name="configuration"></param>
    /// <param name="hub"></param>
    /// <param name="logger"></param>
    /// <param name="options"></param>
    /// <returns></returns>
    internal static IGlobalConfiguration UseSentry(this IGlobalConfiguration configuration, IHub hub, IDiagnosticLogger logger,
        SentryHangfireOptions? options = null)
    {
        SentryJobScopeCloser.AddTo(GlobalJobFilters.Filters, new SentryServerFilter(hub, logger, options));
        return configuration;
    }
}
