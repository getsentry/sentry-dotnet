using Hangfire.Common;
using Hangfire.States;
using Hangfire.Storage;

namespace Sentry.Hangfire;

// Runs after every other filter's OnStateApplied, so they still see the job's scope
internal sealed class SentryJobScopeCloser(SentryServerFilter filter) : IApplyStateFilter
{
    internal const int Order = int.MaxValue;

    public void OnStateApplied(ApplyStateContext context, IWriteOnlyTransaction transaction) =>
        filter.CloseJobScope(context);

    public void OnStateUnapplied(ApplyStateContext context, IWriteOnlyTransaction transaction)
    {
    }

    internal static void AddTo(JobFilterCollection filters, SentryServerFilter filter)
    {
        filters.Add(filter);
        filters.Add(new SentryJobScopeCloser(filter), Order);
    }
}
