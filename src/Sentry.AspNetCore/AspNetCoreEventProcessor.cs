using Sentry.Extensibility;
using Sentry.Internal;

namespace Sentry.AspNetCore;

internal class AspNetCoreEventProcessor : ISentryEventProcessor, ISdkProcessor
{
    public SentryEvent Process(SentryEvent @event)
    {
        @event.ServerName ??= Environment.MachineName;

        return @event;
    }
}
