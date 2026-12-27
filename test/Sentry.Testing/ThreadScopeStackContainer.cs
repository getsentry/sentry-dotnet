using Sentry.Internal.ScopeStack;

namespace Sentry.Testing;

/// <summary>
/// Keeps the scope on the thread that set it, like Sentry.AspNet's, which lives in HttpContext.
/// </summary>
public class ThreadScopeStackContainer : IScopeStackContainer
{
    private readonly ThreadLocal<KeyValuePair<Scope, ISentryClient>[]> _stack = new();

    public KeyValuePair<Scope, ISentryClient>[] Stack
    {
        get => _stack.Value;
        set => _stack.Value = value;
    }
}
