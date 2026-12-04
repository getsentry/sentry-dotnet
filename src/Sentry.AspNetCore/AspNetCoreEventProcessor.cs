using Microsoft.Extensions.Options;
using Sentry.Extensibility;
using Sentry.Internal;

namespace Sentry.AspNetCore;

internal class AspNetCoreEventProcessor(IOptions<SentryAspNetCoreOptions> options) : ISentryEventProcessor, ISdkProcessor
{
    public SentryEvent Process(SentryEvent @event)
    {
        if (@event.ServerName is null && options.Value.AttachServerName)
        {
            @event.ServerName = Environment.MachineName;
        }

        return @event;
    }
}
