using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Microsoft.Maui.LifecycleEvents;

namespace Sentry.Maui.Internal;

/// <summary>
/// MAUI only invokes a lifecycle event handler whose delegate is of the type the platform declares for that event.
/// This creates handlers of those types for platforms we don't reference, such as the community platforms from
/// maui-labs, so we can hook into their lifecycle without taking a dependency on them.
/// </summary>
internal static class LateBoundLifecycleEvents
{
    public static void AddLateBoundEvent(
        this ILifecycleBuilder lifecycle,
        Type? delegateType,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.NonPublicMethods)] Type handlerType,
        string handlerName)
    {
        // The platform isn't part of the app
        if (delegateType is null)
        {
            return;
        }

        var handler = handlerType.GetMethod(handlerName, BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new MissingMethodException(handlerType.FullName, handlerName);

        // MAUI looks events up by the name of their delegate type
        lifecycle.AddEvent(delegateType.Name, Delegate.CreateDelegate(delegateType, handler));
    }
}
