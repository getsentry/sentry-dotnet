using NSubstitute.Extensions;

namespace Sentry.Tests.Internals;

public class GarbageCollectionMonitorTests
{
    [SkippableFact]
    public async Task MonitorGarbageCollection_TaskCancelled_CancelsFullGCNotification()
    {
        // Arrange
        var reset = new ManualResetEventSlim(false);
        var gc = Substitute.For<IGCImplementation>();
        gc.When(x => x.RegisterForFullGCNotification(Arg.Any<int>(), Arg.Any<int>()))
          .Do(_ => reset.Set());
        gc.WaitForFullGCComplete(Arg.Any<TimeSpan>()).Returns(GCNotificationStatus.Succeeded);

        var cancellationTokenSource = new CancellationTokenSource();

        // Act
        var task = GarbageCollectionMonitor.Start(() => { }, cancellationTokenSource.Token, gc);
        reset.Wait(); // Wait until the task is running
        await cancellationTokenSource.CancelAsync();
        await task;

        // Assert
        task.Status.Should().Be(TaskStatus.RanToCompletion);
        gc.Received().CancelFullGCNotification();
    }

    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MonitorGarbageCollection_CancelledWhileWaiting_StopsWithoutWaitingForTimeout(bool gcApproached)
    {
        // Arrange
        using var waiting = new ManualResetEventSlim(false);
        using var notificationCancelled = new ManualResetEventSlim(false);
        var gc = Substitute.For<IGCImplementation>();
        gc.When(x => x.CancelFullGCNotification()).Do(_ => notificationCancelled.Set());

        GCNotificationStatus WaitUntilCancelled()
        {
            waiting.Set();
            return notificationCancelled.Wait(TimeSpan.FromSeconds(30))
                ? GCNotificationStatus.Canceled
                : GCNotificationStatus.Timeout;
        }

        gc.WaitForFullGCApproach(Arg.Any<TimeSpan>())
            .Returns(_ => gcApproached ? GCNotificationStatus.Succeeded : WaitUntilCancelled());
        gc.WaitForFullGCComplete(Arg.Any<TimeSpan>()).Returns(_ => WaitUntilCancelled());

        using var cancellationTokenSource = new CancellationTokenSource();
        var task = GarbageCollectionMonitor.Start(() => { }, cancellationTokenSource.Token, gc);
        waiting.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();

        // Act
        await cancellationTokenSource.CancelAsync();
        var completed = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(10)));

        // Assert
        completed.Should().BeSameAs(task);
        await task;
    }

    [SkippableFact]
    public async Task MonitorGarbageCollection_WaitForFullGCCompleteSucceeds_InvokesOnGarbageCollected()
    {
        // Arrange
        var reset = new ManualResetEventSlim(false);
        var onGarbageCollected = Substitute.For<Action>();
        var gc = Substitute.For<IGCImplementation>();
        gc.When(x => x.RegisterForFullGCNotification(Arg.Any<int>(), Arg.Any<int>()))
          .Do(_ => reset.Set());
        gc.WaitForFullGCApproach(Arg.Any<TimeSpan>()).Returns(GCNotificationStatus.Succeeded, GCNotificationStatus.Timeout);
        gc.WaitForFullGCComplete(Arg.Any<TimeSpan>()).Returns(GCNotificationStatus.Succeeded);

        var cancellationTokenSource = new CancellationTokenSource();

        // Act
        var task = GarbageCollectionMonitor.Start(onGarbageCollected, cancellationTokenSource.Token, gc);
        reset.Wait(); // Wait until the task is running
        await Task.Delay(100); // Give it some time to invoke the callback

        await cancellationTokenSource.CancelAsync();
        await task;

        // Assert
        onGarbageCollected.Received(1).Invoke();
    }

    [SkippableFact]
    public async Task MonitorGarbageCollection_NoFullGCApproaching_DoesNotInvokeOnGarbageCollected()
    {
        // Arrange
        var reset = new ManualResetEventSlim(false);
        var onGarbageCollected = Substitute.For<Action>();
        var gc = Substitute.For<IGCImplementation>();
        gc.When(x => x.RegisterForFullGCNotification(Arg.Any<int>(), Arg.Any<int>()))
          .Do(_ => reset.Set());
        // No full GC is approaching...
        gc.ReturnsForAll(GCNotificationStatus.Timeout);
        // ... but WaitForFullGCComplete keeps returning Succeeded once a previous full GC has completed
        gc.WaitForFullGCComplete(Arg.Any<TimeSpan>()).Returns(GCNotificationStatus.Succeeded);

        var cancellationTokenSource = new CancellationTokenSource();

        // Act
        var task = GarbageCollectionMonitor.Start(onGarbageCollected, cancellationTokenSource.Token, gc);
        reset.Wait(); // Wait until the task is running
        await Task.Delay(100);

        await cancellationTokenSource.CancelAsync();
        await task;

        // Assert
        onGarbageCollected.DidNotReceive().Invoke();
    }

    [SkippableFact]
    public async Task MonitorGarbageCollection_NotificationCancelledElsewhere_RegistersAgain()
    {
        // Arrange
        var registered = new SemaphoreSlim(0);
        var onGarbageCollected = Substitute.For<Action>();
        var gc = Substitute.For<IGCImplementation>();
        gc.When(x => x.RegisterForFullGCNotification(Arg.Any<int>(), Arg.Any<int>()))
          .Do(_ => registered.Release());
        // Another monitor called CancelFullGCNotification, which cancels the process wide registration
        gc.ReturnsForAll(GCNotificationStatus.NotApplicable);

        var cancellationTokenSource = new CancellationTokenSource();

        // Act
        var task = GarbageCollectionMonitor.Start(onGarbageCollected, cancellationTokenSource.Token, gc);
        var registeredAgain = await registered.WaitAsync(TimeSpan.FromSeconds(5))
                              && await registered.WaitAsync(TimeSpan.FromSeconds(5));

        await cancellationTokenSource.CancelAsync();
        await task;

        // Assert
        registeredAgain.Should().BeTrue();
    }

    [SkippableFact]
    public async Task MonitorGarbageCollection_GCException_Throws()
    {
        // Arrange
        var onGarbageCollected = Substitute.For<Action>();
        var gc = Substitute.For<IGCImplementation>();
        gc.When(x => x.RegisterForFullGCNotification(Arg.Any<int>(), Arg.Any<int>()))
          .Do(_ => throw new Exception());

        var cancellationTokenSource = new CancellationTokenSource();

        // Act
        var task = GarbageCollectionMonitor.Start(onGarbageCollected, cancellationTokenSource.Token, gc);
        var timeout = Task.Delay(5000, cancellationTokenSource.Token);
        await Task.WhenAny([task, timeout]);

        // Assert
        task.Status.Should().Be(TaskStatus.Faulted);
        task.Exception.Should().NotBeNull();
    }
}
