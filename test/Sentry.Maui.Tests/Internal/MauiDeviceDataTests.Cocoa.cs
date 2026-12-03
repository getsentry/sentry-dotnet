using Sentry.Maui.Internal;
using Device = Sentry.Protocol.Device;

namespace Sentry.Maui.Tests.Internal;

public class MauiDeviceDataTests
{
    private static readonly TimeSpan MainThreadBlockLimit = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan WorkLimit = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task ApplyMauiDeviceData_OffMainThreadWhileMainThreadIsBlocked_AppliesLastDisplayInfoWithoutWaiting()
    {
        // Arrange
        var expected = await MainThread.InvokeOnMainThreadAsync(() =>
        {
            MauiDeviceData.RefreshDisplayInfo(null);
            return DeviceDisplay.MainDisplayInfo;
        });
        var device = new Device();

        // Act
        var applied = await RunOffMainThreadWhileMainThreadIsBlockedAsync(() =>
        {
            device.ApplyMauiDeviceData(null, null);
            return device;
        });

        // Assert
        applied.Should().NotBeNull();
        device.ScreenResolution.Should().Be($"{(int)expected.Width}x{(int)expected.Height}");
        device.ScreenDensity.Should().Be((float)expected.Density);
    }

    [Fact]
    public async Task ScreenshotAttachmentContent_OffMainThreadWhileMainThreadIsBlocked_GivesUpWithoutScreenshot()
    {
        // Arrange
        var logger = new InMemoryDiagnosticLogger();
        var content = new ScreenshotAttachmentContent(new SentryMauiOptions { Debug = true, DiagnosticLogger = logger });

        // Act
        var stream = await RunOffMainThreadWhileMainThreadIsBlockedAsync(content.GetStream);

        // Assert
        stream.Should().NotBeNull();
        stream.Length.Should().Be(0);
        logger.Entries.Should().Contain(entry =>
            entry.Level == SentryLevel.Warning && entry.Message.StartsWith("The main thread didn't capture the screenshot"));
    }

    private static async Task<T> RunOffMainThreadWhileMainThreadIsBlockedAsync<T>(Func<T> work) where T : class
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new ManualResetEventSlim();
        MainThread.BeginInvokeOnMainThread(() =>
        {
            entered.SetResult();
            release.Wait(MainThreadBlockLimit);
        });
        await entered.Task.ConfigureAwait(false);

        try
        {
            var task = Task.Run(work);
            var finished = await Task.WhenAny(task, Task.Delay(WorkLimit)).ConfigureAwait(false);
            return finished == task ? task.Result : null;
        }
        finally
        {
            release.Set();
        }
    }
}
