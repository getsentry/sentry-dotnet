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
    public async Task ApplyMauiDeviceData_OffMainThread_RefreshesLastDisplayInfoForLaterEvents()
    {
        for (var round = 0; round < 2; round++)
        {
            // Arrange
            MauiDeviceData.ClearLastDisplayInfo();
            await Task.Run(() => new Device().ApplyMauiDeviceData(null, null));
            await Task.Run(() => MainThread.InvokeOnMainThreadAsync(() => { }));
            var device = new Device();

            // Act
            await Task.Run(() => device.ApplyMauiDeviceData(null, null));

            // Assert
            device.ScreenResolution.Should().NotBeNull($"round {round} should apply the refreshed display info");
        }
    }

    [Fact]
    public async Task ScreenshotAttachmentContent_OffMainThreadWhileMainThreadIsBlocked_GivesUpWithoutScreenshot()
    {
        // Arrange
        var logger = new InMemoryDiagnosticLogger();
        var content = new ScreenshotAttachmentContent(new SentryMauiOptions { Debug = true, DiagnosticLogger = logger });

        // Act
        var streams = await RunOffMainThreadWhileMainThreadIsBlockedAsync(() => new[] { content.GetStream(), content.GetStream() });

        // Assert
        streams.Should().NotBeNull();
        streams.Should().AllSatisfy(stream => stream.Length.Should().Be(0));
        logger.Entries.Where(entry => entry.Level == SentryLevel.Warning).Select(entry => entry.Message).Should().SatisfyRespectively(
            first => first.Should().StartWith("The main thread didn't capture the screenshot"),
            second => second.Should().StartWith("The main thread hasn't run the previous screenshot capture"));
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
