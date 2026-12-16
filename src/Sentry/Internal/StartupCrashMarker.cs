using Sentry.Extensibility;

namespace Sentry.Internal;

/// <summary>
/// Remembers on disk that the app crashed right after SDK init, so that the next init can wait for the crash to be sent.
/// </summary>
/// <remarks>
/// See https://develop.sentry.dev/sdk/telemetry/errors/#spec-startup-crash-detection
/// </remarks>
internal class StartupCrashMarker
{
    internal const string FileName = ".startup-crash";

    private static readonly TimeSpan DetectionDuration = TimeSpan.FromSeconds(2);

    private readonly SentryOptions _options;
    private readonly Func<long> _getTimestamp;

    private long? _detectionStartTimestamp;

    public StartupCrashMarker(SentryOptions options, Func<long>? getTimestamp = null)
    {
        _options = options;
        _getTimestamp = getTimestamp ?? Stopwatch.GetTimestamp;
    }

    public void StartDetection() => _detectionStartTimestamp = _getTimestamp();

    public void WriteIfStartupCrash()
    {
        if (_options.DisableFileWrite || _detectionStartTimestamp is null)
        {
            return;
        }

        var secondsSinceInit = (double)(_getTimestamp() - _detectionStartTimestamp.Value) / Stopwatch.Frequency;
        if (secondsSinceInit > DetectionDuration.TotalSeconds)
        {
            return;
        }

        try
        {
            var directory = _options.TryGetProcessSpecificCacheDirectoryPath();
            if (directory is null)
            {
                return;
            }

            _options.FileSystem.CreateDirectory(directory);
            _options.FileSystem.WriteAllTextToFile(Path.Combine(directory, FileName), string.Empty);
            _options.LogDebug("The app crashed right after SDK init. The next init will wait for the crash to be sent.");
        }
        catch (Exception ex)
        {
            _options.LogError(ex, "Failed to write the startup crash marker.");
        }
    }

    public bool TryClear()
    {
        var directory = _options.TryGetProcessSpecificCacheDirectoryPath();
        if (directory is null)
        {
            return false;
        }

        var path = Path.Combine(directory, FileName);
        if (!_options.FileSystem.FileExists(path))
        {
            return false;
        }

        try
        {
            _options.FileSystem.DeleteFile(path);
        }
        catch (Exception ex)
        {
            _options.LogError(ex, "Failed to delete the startup crash marker.");
        }

        return true;
    }
}
