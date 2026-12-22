using Microsoft.Extensions.Logging;

namespace Sentry.Extensions.Logging;

/// <summary>
/// An implementation of <see cref="ILogEntryFilter" /> that invokes a <see cref="Func{T1, T2, T3, T4, TResult}" />
/// </summary>
/// <inheritdoc />
public class DelegateLogEntryFilter : ILogEntryFilter
{
    private readonly Func<string, LogLevel, EventId, Exception?, bool> _filter;

    /// <summary>
    /// Creates a new instance of <see cref="DelegateLogEntryFilter"/>
    /// </summary>
    /// <param name="filter">The filter <see langword="delegate"/>.</param>
    public DelegateLogEntryFilter(Func<string, LogLevel, EventId, Exception?, bool> filter)
    {
        ArgumentNullException.ThrowIfNull(filter);

        _filter = filter;
    }

    /// <inheritdoc />
    public bool Filter(
        string categoryName,
        LogLevel logLevel,
        EventId eventId,
        Exception? exception)
        => _filter(
            categoryName,
            logLevel,
            eventId,
            exception);
}
