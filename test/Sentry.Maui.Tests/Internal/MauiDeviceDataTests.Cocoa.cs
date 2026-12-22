using System.Diagnostics;
using Sentry.Maui.Internal;
using Device = Sentry.Protocol.Device;

namespace Sentry.Maui.Tests.Internal;

public partial class MauiDeviceDataTests
{
    private static readonly TimeSpan MainThreadBlockLimit = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan WorkLimit = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task ApplyCocoaDisplayInfo_OffMainThreadWhileMainThreadIsBlocked_AppliesLastDisplayInfoAfterOneShortWait()
    {
        // Arrange
        var expected = await MainThread.InvokeOnMainThreadAsync(() =>
        {
            MauiDeviceData.RefreshDisplayInfo(null);
            return DeviceDisplay.MainDisplayInfo;
        });
        var devices = Enumerable.Range(0, 20).Select(_ => new Device()).ToArray();

        // Act
        var laterEvents = await RunOffMainThreadWhileMainThreadIsBlockedAsync(() =>
        {
            devices[0].ApplyCocoaDisplayInfo(null);
            var timer = Stopwatch.StartNew();
            foreach (var device in devices.Skip(1))
            {
                device.ApplyCocoaDisplayInfo(null);
            }
            timer.Stop();
            return timer;
        });

        // Assert
        laterEvents.Should().NotBeNull();
        laterEvents.Elapsed.Should().BeLessThan(TimeSpan.FromMilliseconds(50), "only the first event should wait for the blocked main thread");
        devices.Should().AllSatisfy(device =>
        {
            device.ScreenResolution.Should().Be($"{(int)expected.Width}x{(int)expected.Height}");
            device.ScreenDensity.Should().Be((float)expected.Density);
        });
    }

    [Fact]
    public async Task ApplyMauiDeviceData_OffMainThreadWhileMainThreadIsFree_AppliesFreshDisplayInfo()
    {
        for (var round = 0; round < 2; round++)
        {
            string resolution = null;
            for (var attempt = 0; attempt < 20 && resolution is null; attempt++)
            {
                // Arrange
                MauiDeviceData.ClearLastDisplayInfo();
                var device = new Device();

                // Act
                await Task.Run(() => device.ApplyMauiDeviceData(null, null));
                await Task.Run(() => MainThread.InvokeOnMainThreadAsync(() => { }));
                resolution = device.ScreenResolution;
            }

            // Assert
            resolution.Should().NotBeNull($"round {round} should apply the display info read on the main thread");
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
