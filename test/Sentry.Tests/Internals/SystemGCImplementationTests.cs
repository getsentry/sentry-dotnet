#if MEMORY_DUMP_SUPPORTED
namespace Sentry.Tests.Internals;

public class SystemGCImplementationTests
{
    [Fact]
    public async Task CancelFullGCNotification_WhileWaitingForFullGC_ReleasesWait()
    {
        // Arrange
        var gc = new SystemGCImplementation();
        gc.RegisterForFullGCNotification(10, 10);
        var waiting = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var wait = Task.Run(() =>
        {
            waiting.SetResult(true);
            return gc.WaitForFullGCApproach(TimeSpan.FromSeconds(30));
        });
        await waiting.Task;
        await Task.Delay(100);

        // Act
        gc.CancelFullGCNotification();

        // Assert
        var completed = await Task.WhenAny(wait, Task.Delay(TimeSpan.FromSeconds(10)));
        completed.Should().BeSameAs(wait);
    }
}
#endif
