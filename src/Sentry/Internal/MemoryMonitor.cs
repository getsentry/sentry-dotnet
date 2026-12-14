/*
 * dotnet-gcdump needs .NET 6 or later:
 * https://www.nuget.org/packages/dotnet-gcdump#supportedframeworks-body-tab
 *
 * Also `GC.GetGCMemoryInfo()` is not available in NetFX or NetStandard
 */
#if MEMORY_DUMP_SUPPORTED

using System.ComponentModel;
using Sentry.Extensibility;
using Sentry.Internal.Extensions;

namespace Sentry.Internal;

internal sealed class MemoryMonitor : IDisposable
{
    private readonly long _totalMemory;

    private readonly SentryOptions _options;
    private readonly HeapDumpOptions _dumpOptions;

    private readonly GarbageCollectionMonitor _monitor;

    private readonly Action _onCaptureDump; // Just for testing purposes
    private readonly Action<string> _onDumpCollected;

    public MemoryMonitor(SentryOptions options, Action<string> onDumpCollected, Action? onCaptureDump = null, GarbageCollectionMonitor? monitor = null)
    {
        if (options.HeapDumpOptions is null)
        {
            throw new ArgumentException("No heap dump options provided", nameof(options));
        }

        _options = options;
        _dumpOptions = options.HeapDumpOptions;
        _onDumpCollected = onDumpCollected;
        _onCaptureDump = onCaptureDump ?? CaptureMemoryDump;

        _monitor = monitor ?? GarbageCollectionMonitor.Shared;
        _totalMemory = _monitor.TotalAvailableMemoryBytes;
        _monitor.Subscribe(this);
    }

    internal void CheckMemoryUsage()
    {
        var eventTime = DateTimeOffset.UtcNow;
        if (!_dumpOptions.Debouncer.CanProcess(eventTime))
        {
            return;
        }

        var usedMemory = Environment.WorkingSet;
        if (!_dumpOptions.Trigger(usedMemory, _totalMemory))
        {
            return;
        }

        _dumpOptions.Debouncer.RecordOccurence(eventTime);

        var usedMemoryPercentage = ((double)usedMemory / _totalMemory) * 100;
        _options.LogDebug("Auto heap dump triggered: Total: {0:N0} bytes, Used: {1:N0} bytes ({2:N2}%)",
            _totalMemory, usedMemory, usedMemoryPercentage);
        _onCaptureDump();
    }

    public void CaptureMemoryDump() => CaptureMemoryDump(DefaultProcessRunner);

    /// <summary>
    /// Override used for testing
    /// </summary>
    internal void CaptureMemoryDump(Action<string> dumpProcessRunner)
    {
        if (_options.DisableFileWrite)
        {
            _options.LogDebug("File write has been disabled via the options. Unable to create memory dump.");
            return;
        }

        var dumpFile = TryGetDumpLocation();
        if (dumpFile is null)
        {
            return;
        }

        dumpProcessRunner.Invoke(dumpFile);

        if (!_options.FileSystem.FileExists(dumpFile))
        {
            // if this happens, hopefully there would be more information in the standard output from the process above
            _options.LogError("Unexpected error creating memory dump. Use debug-level to see output of dotnet-gcdump.");
            return;
        }

        _onDumpCollected(dumpFile);
    }

    /// <summary>
    /// Default process runner for the memory dump command
    /// </summary>
    /// <remarks>
    /// This code hangs the test runners on Windows in CI so must be mocked for testing.
    /// </remarks>
    private void DefaultProcessRunner(string dumpFile)
    {
        _options.LogDebug($"Starting process: dotnet-gcdump collect -v -p {Environment.ProcessId} -o {dumpFile}");
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo
        {
            FileName = "dotnet-gcdump",
            ArgumentList = { "collect", "-v", "-p", Environment.ProcessId.ToString(), "-o", dumpFile },
            RedirectStandardOutput = true,
            RedirectStandardError = false,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        try
        {
            process.Start();
        }
        catch (Win32Exception ex)
        {
            _options.LogError(ex, "Unable to start dotnet-gcdump. Is it installed and on the PATH?");
            return;
        }
        while (!process.StandardOutput.EndOfStream)
        {
            if (process.StandardOutput.ReadLine() is { } line)
            {
                _options.LogDebug($"gcdump: {line}");
            }
        }
#if NET8_0_OR_GREATER
        process.WaitForExit(TimeSpan.FromSeconds(5));
#else
        process.WaitForExit(5000);
#endif
    }

    internal string? TryGetDumpLocation()
    {
        try
        {
            var rootPath = _options.CacheDirectoryPath ??
                           Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var directoryPath = Path.Combine(rootPath, "Sentry", _options.Dsn!.GetHashString());
            var fileSystem = _options.FileSystem;

            if (!fileSystem.CreateDirectory(directoryPath))
            {
                _options.LogWarning("Failed to create a directory for memory dump ({0}).", directoryPath);
                return null;
            }
            _options.LogDebug("Created directory for heap dump ({0}).", directoryPath);

            var timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            var processId = Environment.ProcessId;
            var filePath = Path.Combine(directoryPath, $"{timestamp}_{processId}.gcdump");
            if (fileSystem.FileExists(filePath))
            {
                _options.LogWarning("Duplicate dump file detected.");
                return null;
            }

            return filePath;
        }
        // If there's no write permission or the platform doesn't support this, we handle simply log and bug out
        catch (Exception ex)
        {
            _options.LogError(ex, "Failed to resolve appropriate memory dump location.");
            return null;
        }
    }

    internal void LogError(Exception error) => _options.LogError(error, "Garbage collection monitor failed");

    public void Dispose() => _monitor.Unsubscribe(this);
}

#endif
