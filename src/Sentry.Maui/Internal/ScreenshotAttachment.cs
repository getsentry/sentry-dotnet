using Sentry.Extensibility;

namespace Sentry.Maui.Internal;

internal class ScreenshotAttachment : SentryAttachment
{
    public ScreenshotAttachment(SentryMauiOptions options)
        : base(
            AttachmentType.Default,
            new ScreenshotAttachmentContent(options),
            "screenshot.jpg",
            "image/jpeg")
    {
    }
}

internal class ScreenshotAttachmentContent : IAttachmentContent
{
    private readonly SentryMauiOptions _options;

#if ANDROID
    private static readonly Lock JniLock = new();
#endif

#if __IOS__
    private static readonly TimeSpan MainThreadTimeout = TimeSpan.FromSeconds(1);
    private static Task<Stream>? AbandonedCapture;
#endif

    public ScreenshotAttachmentContent(SentryMauiOptions options)
    {
        _options = options;
    }

    public Stream GetStream()
    {
        try
        {
            return GetStreamInternal();
        }
        catch (Exception ex)
        {
            // See https://github.com/getsentry/sentry-dotnet/issues/3880#issuecomment-2640159466
            _options.LogError("Failed to capture screenshot", ex);
            // Return empty stream since calling code may assume a non-null return value
            // E.g. https://github.com/getsentry/sentry-dotnet/blob/db5606833a4b0662c6bea0663cca10cb05fb5157/src/Sentry/Protocol/Envelopes/EnvelopeItem.cs#L332-L333
            return new MemoryStream();
        }
    }

    private Stream GetStreamInternal()
    {
        var stream = Stream.Null;
        // Not including this on Windows specific build because on WinUI this can deadlock.
#if (__ANDROID__ || __IOS__ || MACOS)
        Stream CaptureScreenBlocking()
        {
            // This actually runs synchronously (returning Task.FromResult) on the following platforms:
            // Android: https://github.com/dotnet/maui/blob/3c7b65264d2f341a48db32263a271fd8718cfd23/src/Essentials/src/Screenshot/Screenshot.android.cs#L49
            // iOS: https://github.com/dotnet/maui/blob/3c7b65264d2f341a48db32263a271fd8718cfd23/src/Essentials/src/Screenshot/Screenshot.ios.cs#L49
            var screen = Screenshot.Default.CaptureAsync().ConfigureAwait(false).GetAwaiter().GetResult();
            return screen.OpenReadAsync(ScreenshotFormat.Jpeg).ConfigureAwait(false).GetAwaiter().GetResult();
        }

        if (!Screenshot.Default.IsCaptureSupported)
        {
            _options.LogDebug("Capturing screenshot not supported");
            return stream;
        }

#endif
#if __IOS__
        if (MainThread.IsMainThread)
        {
            stream = CaptureScreenBlocking();
        }
        else
        {
            if (Volatile.Read(ref AbandonedCapture) is { IsCompleted: false })
            {
                _options.LogWarning("The main thread hasn't run the previous screenshot capture yet. Sending the event without a screenshot.");
                return stream;
            }

            // Screenshots have to be captured from the UI thread on iOS
            var abandoned = new StrongBox<bool>();
            var capture = MainThread.InvokeOnMainThreadAsync(async () =>
            {
                if (Volatile.Read(ref abandoned.Value))
                {
                    return Stream.Null;
                }

                var screen = await Screenshot.Default.CaptureAsync().ConfigureAwait(true);

                return await screen.OpenReadAsync(ScreenshotFormat.Jpeg).ConfigureAwait(true);
            });

            if (Task.WaitAny([capture], MainThreadTimeout) == -1)
            {
                Volatile.Write(ref abandoned.Value, true);
                Volatile.Write(ref AbandonedCapture, capture);
                _options.LogWarning("The main thread didn't capture the screenshot within {0} ms. Sending the event without it.",
                    MainThreadTimeout.TotalMilliseconds);
                capture.ContinueWith(static late =>
                {
                    if (late.Status == TaskStatus.RanToCompletion)
                    {
                        late.Result.Dispose();
                    }
                    else
                    {
                        _ = late.Exception;
                    }
                }, TaskContinuationOptions.ExecuteSynchronously);
                return stream;
            }

            stream = capture.ConfigureAwait(false).GetAwaiter().GetResult();
        }
#elif MACOS
        if (Foundation.NSThread.IsMain)
        {
            stream = CaptureScreenBlocking();
        }
        else
        {
            // AppKit windows have to be captured from the main thread
            Exception? error = null;
            AppKit.NSApplication.SharedApplication.InvokeOnMainThread(() =>
            {
                try
                {
                    stream = CaptureScreenBlocking();
                }
                catch (Exception e)
                {
                    error = e;
                }
            });
            if (error is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
            }
        }
#elif __ANDROID__
        // Capturing screenshots is not threadsafe on Android
        lock (JniLock)
        {
            stream = CaptureScreenBlocking();
        }
#endif
        return stream;
    }
}
