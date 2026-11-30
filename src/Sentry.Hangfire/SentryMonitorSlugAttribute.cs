using Hangfire.Client;
using Hangfire.Common;

namespace Sentry.Hangfire;

/// <summary>
/// Sentry Monitor Slug Attribute
/// </summary>
/// <param name="monitorSlug">
/// The slug of the monitor. When you create a monitor in Sentry, its slug is derived from the monitor name.
/// Copy it from the monitor's details page.
/// </param>
public class SentryMonitorSlugAttribute(string monitorSlug) : JobFilterAttribute, IClientFilter
{
    private readonly string? _monitorSlug = monitorSlug;

    internal string? MonitorSlug => _monitorSlug;

    /// <inheritdoc />
    public void OnCreating(CreatingContext context)
    {
        context.SetJobParameter(SentryServerFilter.SentryMonitorSlugKey, _monitorSlug);
    }

    /// <inheritdoc />
    public void OnCreated(CreatedContext context)
    { }
}
