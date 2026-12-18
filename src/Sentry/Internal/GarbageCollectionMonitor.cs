namespace Sentry.Internal;

/// <summary>
/// Simple class to detect when Full Garbage Collection occurs
/// </summary>
internal sealed class GarbageCollectionMonitor
{
    private const int MaxGenerationThreshold = 10;
    private const int LargeObjectHeapThreshold = 10;

#if MEMORY_DUMP_SUPPORTED
    public static GarbageCollectionMonitor Shared { get; } = new(new SystemGCImplementation());

    private readonly IGCImplementation _gc;
    private readonly List<MemoryMonitor> _subscribers = new();
    private Task _loop = Task.CompletedTask;
    private CancellationTokenSource? _stop;

    public GarbageCollectionMonitor(IGCImplementation gc) => _gc = gc;

    public long TotalAvailableMemoryBytes => _gc.TotalAvailableMemoryBytes;

    public void Subscribe(MemoryMonitor subscriber)
    {
        lock (_subscribers)
        {
            _subscribers.Add(subscriber);
            if (_stop == null || _loop.IsCompleted)
            {
                _stop?.Dispose();
                _stop = new CancellationTokenSource();
                var token = _stop.Token;
                // Registration must wait for the previous loop's final cancellation.
                _loop = _loop.ContinueWith(_ => Run(token), TaskScheduler.Default);
            }
        }
    }

    public void Unsubscribe(MemoryMonitor subscriber)
    {
        lock (_subscribers)
        {
            if (!_subscribers.Remove(subscriber) || _subscribers.Count != 0)
            {
                return;
            }

            var stop = _stop!;
            _stop = null;
            _loop = Task.WhenAll(_loop, stop.CancelAsync()).ContinueWith(t =>
            {
                stop.Dispose();
                if (t.Exception is { } error)
                {
                    subscriber.LogError(error, "Failed to stop the garbage collection monitor");
                }
            }, TaskScheduler.Default);
        }
    }

    private MemoryMonitor[] Subscribers(CancellationToken token)
    {
        lock (_subscribers)
        {
            return token.IsCancellationRequested ? [] : _subscribers.ToArray();
        }
    }

    private void Run(CancellationToken token)
    {
        if (token.IsCancellationRequested)
        {
            return;
        }

        try
        {
            MonitorGarbageCollection(() =>
            {
                foreach (var subscriber in Subscribers(token))
                {
                    try
                    {
                        subscriber.CheckMemoryUsage();
                    }
                    catch (Exception e)
                    {
                        subscriber.LogError(e, "Failed to check memory usage for an automatic heap dump");
                    }
                }
            }, token, _gc);
        }
        // Once cancellation is requested there are no subscribers left to log to, so let the error through to
        // the continuation in Unsubscribe, which logs it.
        catch (Exception e) when (!token.IsCancellationRequested)
        {
            foreach (var subscriber in Subscribers(token))
            {
                subscriber.LogError(e, "Garbage collection monitor failed");
            }
        }
    }
#endif

    public static Task Start(Action onGarbageCollected, CancellationToken cancellationToken, IGCImplementation? gc = null) =>
        Task.Run(() => MonitorGarbageCollection(onGarbageCollected, cancellationToken, gc), cancellationToken);

    private static void MonitorGarbageCollection(Action onGarbageCollected, CancellationToken cancellationToken, IGCImplementation? gc = null)
    {
        gc ??= new SystemGCImplementation();
        try
        {
            gc.RegisterForFullGCNotification(MaxGenerationThreshold, LargeObjectHeapThreshold);
            // Wakes the waits below, which don't take a cancellation token.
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
                        // The registration is per process, so it gets cancelled if another component
                        // cancels it. Register again instead of spinning on NotApplicable.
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
