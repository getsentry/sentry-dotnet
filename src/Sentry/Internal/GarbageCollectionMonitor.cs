using Sentry.Extensibility;

namespace Sentry.Internal;

/// <summary>
/// Simple class to detect when Full Garbage Collection occurs
/// </summary>
internal sealed class GarbageCollectionMonitor
{
    private const int MaxGenerationThreshold = 10;
    private const int LargeObjectHeapThreshold = 10;

    public static Task Start(Action onGarbageCollected, CancellationToken cancellationToken, IGCImplementation? gc = null) =>
        Task.Run(() => MonitorGarbageCollection(onGarbageCollected, cancellationToken, gc), cancellationToken);

    private static void MonitorGarbageCollection(Action onGarbageCollected, CancellationToken cancellationToken, IGCImplementation? gc = null)
    {
        gc ??= new SystemGCImplementation();
        try
        {
            gc.RegisterForFullGCNotification(MaxGenerationThreshold, LargeObjectHeapThreshold);
            // The waits below don't take a cancellation token, but cancelling the notification makes them return.
            using var registration = cancellationToken.Register(gc.CancelFullGCNotification);
            var timeout = TimeSpan.FromSeconds(1);
            var gcApproached = false;
            while (!cancellationToken.IsCancellationRequested)
            {
                // Wait for the approach notification before waiting for completion. Once a full GC has completed,
                // WaitForFullGCComplete keeps returning Succeeded until the next approach is signaled, so waiting
                // for completion alone would spin.
                var status = gcApproached ? gc.WaitForFullGCComplete(timeout) : gc.WaitForFullGCApproach(timeout);
                switch (status)
                {
                    case GCNotificationStatus.Succeeded when gcApproached:
                        gcApproached = false;
                        onGarbageCollected?.Invoke();
                        break;
                    case GCNotificationStatus.Succeeded:
                        gcApproached = true;
                        break;
                    case GCNotificationStatus.NotApplicable:
                        // The registration is per process, so it gets cancelled if another monitor stops (e.g. when
                        // the SDK is re-initialized). Register again instead of spinning on NotApplicable.
                        gcApproached = false;
                        gc.RegisterForFullGCNotification(MaxGenerationThreshold, LargeObjectHeapThreshold);
                        break;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Ignore
        }
        finally
        {
            gc.CancelFullGCNotification();
        }
    }
}
