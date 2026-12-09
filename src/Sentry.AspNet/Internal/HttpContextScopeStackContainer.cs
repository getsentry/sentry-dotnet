using Sentry.Internal.ScopeStack;

namespace Sentry.AspNet.Internal;

internal class HttpContextScopeStackContainer : IScopeStackContainer
{
    private const string FieldName = "__SentryScopeStack";

    // Used when there is no HttpContext. Flows with the async context, so threads that don't share
    // an execution flow don't share a scope stack.
    private readonly AsyncLocal<KeyValuePair<Scope, ISentryClient>[]?> _fallbackStack = new();

    public KeyValuePair<Scope, ISentryClient>[]? Stack
    {
        get
        {
            if (HttpContext.Current is { } currentContext)
            {
                return currentContext.Items[FieldName] as KeyValuePair<Scope, ISentryClient>[];
            }
            return _fallbackStack.Value;
        }
        set
        {
            if (HttpContext.Current is { } currentContext)
            {
                currentContext.Items[FieldName] = value;
            }
            else
            {
                _fallbackStack.Value = value;
            }
        }
    }
}
