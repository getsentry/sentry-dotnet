#if MEMORY_DUMP_SUPPORTED
namespace Sentry.Tests.Internals;

public class MemoryMonitorTests
{
    private HeapDumpTrigger NeverTrigger { get; } = (_, _) => false;
    private HeapDumpTrigger AlwaysTrigger { get; } = (_, _) => true;

    private class Fixture
    {
        public IGCImplementation GCImplementation { get; set; }

        public SentryOptions Options { get; set; } = new() { Dsn = ValidDsn };

        public Action<string> OnDumpCollected { get; set; } = _ => { };

        public Action OnCaptureDump { get; set; } = null;

        private const short ThresholdPercentage = 5;

        public static IGCImplementation MockGCImplementation()
        {
            var gc = Substitute.For<IGCImplementation>();
            gc.TotalAvailableMemoryBytes.Returns(1024 * 1024 * 1024);
            return gc;
        }

        private GarbageCollectionMonitor _monitor;

        public MemoryMonitor GetSut()
        {
            Options.AddDiagnosticLoggerSubstitute();
            _monitor ??= new GarbageCollectionMonitor(GCImplementation ?? MockGCImplementation());
            return new MemoryMonitor(Options, OnDumpCollected, OnCaptureDump, _monitor);
        }
    }

    private sealed class TestGC : IGCImplementation
    {
        public long TotalAvailableMemoryBytes => 1024 * 1024 * 1024;
        public readonly SemaphoreSlim Registered = new(0);
        public readonly SemaphoreSlim Approach = new(0);
        public readonly SemaphoreSlim Cancelling = new(0);
        public readonly SemaphoreSlim CancelPermits = new(0);
        public volatile bool HoldCancels;
        public int Registrations;

        public void RegisterForFullGCNotification(int maxGenerationThreshold, int largeObjectHeapThreshold)
        {
            Interlocked.Increment(ref Registrations);
            Registered.Release();
        }

        public GCNotificationStatus WaitForFullGCApproach(TimeSpan timeout) =>
            Approach.Wait(timeout) ? GCNotificationStatus.Succeeded : GCNotificationStatus.Timeout;

        public GCNotificationStatus WaitForFullGCComplete(TimeSpan timeout) => GCNotificationStatus.Succeeded;

        public void CancelFullGCNotification()
        {
            Cancelling.Release();
            if (HoldCancels)
            {
                CancelPermits.Wait(TimeSpan.FromSeconds(10));
            }
        }
    }

    [Fact]
    public async Task OverlappingMonitors_OnlyLastDisposalCancels()
    {
        var gc = new TestGC();
        _fixture.GCImplementation = gc;
        _fixture.Options.EnableHeapDumps(AlwaysTrigger);
        using var first = _fixture.GetSut();
        (await gc.Registered.WaitAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();

        var captured = new SemaphoreSlim(0);
        _fixture.OnCaptureDump = () => captured.Release();
        using var second = _fixture.GetSut();
        first.Dispose();
        gc.Cancelling.CurrentCount.Should().Be(0);
        captured.CurrentCount.Should().Be(0);
        gc.Approach.Release();
        (await captured.WaitAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();
        gc.Registrations.Should().Be(1);
        second.Dispose();
        (await gc.Cancelling.WaitAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();
    }

    [Fact]
    public async Task Restart_WaitsForEveryCancellationWithoutBlockingDispose()
    {
        var gc = new TestGC();
        _fixture.GCImplementation = gc;
        _fixture.Options.EnableHeapDumps(AlwaysTrigger);
        var first = _fixture.GetSut();
        (await gc.Registered.WaitAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();
        gc.HoldCancels = true;
        await Task.Run(first.Dispose).WaitAsync(TimeSpan.FromSeconds(5));
        var captured = new SemaphoreSlim(0);
        _fixture.OnCaptureDump = () => captured.Release();
        using var second = _fixture.GetSut();
        try
        {
            // The token's callback cancels first, then the old loop's finally. The next loop must wait for both.
            for (var i = 0; i < 2; i++)
            {
                (await gc.Cancelling.WaitAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();
                (await gc.Registered.WaitAsync(TimeSpan.FromMilliseconds(200))).Should().BeFalse();
                gc.CancelPermits.Release();
            }
        }
        finally
        {
            gc.HoldCancels = false;
            gc.CancelPermits.Release(2);
        }

        (await gc.Registered.WaitAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();
        gc.Registrations.Should().Be(2);
        gc.Approach.Release();
        (await captured.WaitAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();
    }

    [Fact]
    public async Task ThrowingSubscriber_LogsAndContinuesNotifyingOtherSubscribers()
    {
        var gc = new TestGC();
        _fixture.GCImplementation = gc;
        _fixture.Options.EnableHeapDumps(AlwaysTrigger, Debouncer.PerApplicationLifetime(int.MaxValue));
        var failure = new InvalidOperationException();
        _fixture.OnCaptureDump = () => throw failure;
        using var first = _fixture.GetSut();
        (await gc.Registered.WaitAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();
        var logger = _fixture.Options.DiagnosticLogger;
        var captured = new SemaphoreSlim(0);
        _fixture.Options = new SentryOptions { Dsn = ValidDsn };
        _fixture.Options.EnableHeapDumps(AlwaysTrigger, Debouncer.PerApplicationLifetime(int.MaxValue));
        _fixture.OnCaptureDump = () => captured.Release();
        using var second = _fixture.GetSut();
        gc.Approach.Release(2);
        (await captured.WaitAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();
        (await captured.WaitAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();
        logger.Received(2).Log(SentryLevel.Error, "Failed to check memory usage for an automatic heap dump", failure,
            Arg.Any<object[]>());
    }

    private sealed class FailingGC : IGCImplementation
    {
        public long TotalAvailableMemoryBytes => 1024 * 1024 * 1024;
        public readonly InvalidOperationException Failure = new();
        public readonly SemaphoreSlim AllowFailure = new(0);

        public void RegisterForFullGCNotification(int maxGenerationThreshold, int largeObjectHeapThreshold)
        {
            AllowFailure.Wait(TimeSpan.FromSeconds(10));
            throw Failure;
        }

        public GCNotificationStatus WaitForFullGCApproach(TimeSpan timeout) => GCNotificationStatus.Timeout;
        public GCNotificationStatus WaitForFullGCComplete(TimeSpan timeout) => GCNotificationStatus.Timeout;
        public void CancelFullGCNotification() { }
    }

    [Fact]
    public async Task MonitorFailure_LogsToSubscribers()
    {
        var gc = new FailingGC();
        _fixture.GCImplementation = gc;
        _fixture.Options.EnableHeapDumps(AlwaysTrigger);
        using var sut = _fixture.GetSut();
        var logged = new SemaphoreSlim(0);
        _fixture.Options.DiagnosticLogger!
            .When(x => x.Log(SentryLevel.Error, "Garbage collection monitor failed", gc.Failure, Arg.Any<object[]>()))
            .Do(_ => logged.Release());
        gc.AllowFailure.Release();
        (await logged.WaitAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();
    }

    private sealed class FailingCancelGC : IGCImplementation
    {
        public long TotalAvailableMemoryBytes => 1024 * 1024 * 1024;
        public readonly InvalidOperationException Failure = new();
        public readonly SemaphoreSlim Registered = new(0);

        public void RegisterForFullGCNotification(int maxGenerationThreshold, int largeObjectHeapThreshold) { }

        private int _cancels;
        private readonly SemaphoreSlim _cancelled = new(0);

        public GCNotificationStatus WaitForFullGCApproach(TimeSpan timeout)
        {
            // Keep the registration alive until the queued cancellation callback runs.
            Registered.Release();
            if (!_cancelled.Wait(TimeSpan.FromSeconds(10)))
            {
                throw new TimeoutException();
            }

            return GCNotificationStatus.Timeout;
        }

        public GCNotificationStatus WaitForFullGCComplete(TimeSpan timeout) => GCNotificationStatus.Timeout;

        // The token's callback cancels first and succeeds; the loop's own cancel in its finally fails.
        public void CancelFullGCNotification()
        {
            if (Interlocked.Increment(ref _cancels) > 1)
            {
                throw Failure;
            }

            _cancelled.Release();
        }
    }

    [Fact]
    public async Task ShutdownFailure_LogsWhenStopping()
    {
        var gc = new FailingCancelGC();
        _fixture.GCImplementation = gc;
        _fixture.Options.EnableHeapDumps(AlwaysTrigger);
        var sut = _fixture.GetSut();
        (await gc.Registered.WaitAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();
        var logged = new SemaphoreSlim(0);
        _fixture.Options.DiagnosticLogger!
            .When(x => x.Log(SentryLevel.Error, "Failed to stop the garbage collection monitor",
                Arg.Is<Exception>(e => e is AggregateException &&
                    ((AggregateException)e).Flatten().InnerExceptions.Contains(gc.Failure)),
                Arg.Any<object[]>()))
            .Do(_ => logged.Release());
        sut.Dispose();
        (await logged.WaitAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();
    }

    private readonly Fixture _fixture = new();

    [Fact]
    public void Constructor_NoHeapdumpsConfigured_Throws()
    {
        var doNothing = new Action(() => { });

        // Arrange
        _fixture.Options.HeapDumpOptions = null;

        // Act
        MemoryMonitor sut = null;
        try
        {
            Assert.Throws<ArgumentException>(() => sut = new MemoryMonitor(
                _fixture.Options, _fixture.OnDumpCollected, doNothing, new GarbageCollectionMonitor(Fixture.MockGCImplementation())
            ));
        }
        finally
        {
            sut?.Dispose();
        }
    }

    [Fact]
    public void Dispose_NormalShutdown_DoesNotLogError()
    {
        // Arrange
        _fixture.Options.EnableHeapDumps(NeverTrigger);
        var sut = _fixture.GetSut();

        // Act
        sut.Dispose();

        // Assert
        _fixture.Options.DiagnosticLogger.DidNotReceive()
            .Log(SentryLevel.Error, Arg.Any<string>(), Arg.Any<Exception>(), Arg.Any<object[]>());
    }

    [Fact]
    public void Dispose_MonitorRunning_StopsMonitor()
    {
        // Arrange
        var started = new ManualResetEventSlim(false);
        var stopped = new ManualResetEventSlim(false);
        var gc = Fixture.MockGCImplementation();
        gc.When(x => x.RegisterForFullGCNotification(Arg.Any<int>(), Arg.Any<int>())).Do(_ => started.Set());
        gc.When(x => x.CancelFullGCNotification()).Do(_ => stopped.Set());
        _fixture.GCImplementation = gc;
        _fixture.Options.EnableHeapDumps(NeverTrigger);
        var sut = _fixture.GetSut();
        started.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();

        // Act
        sut.Dispose();

        // Assert
        stopped.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();
    }

    [Fact]
    public void CheckMemoryUsage_Debounced_DoesNotCapture()
    {
        // Arrange
        _fixture.Options.EnableHeapDumps(
            AlwaysTrigger,
            Debouncer.PerApplicationLifetime(0) // always debounce
        );
        var dumpCaptured = false;
        _fixture.OnCaptureDump = () => dumpCaptured = true;
        using var sut = _fixture.GetSut();

        // Act
        sut.CheckMemoryUsage();

        // Assert
        dumpCaptured.Should().BeFalse();
    }

    [Fact]
    public void CheckMemoryUsage_NotTriggered_DoesNotCapture()
    {
        // Arrange
        _fixture.Options.EnableHeapDumps(
            NeverTrigger,
            Debouncer.PerApplicationLifetime(int.MaxValue) // never debounce
        );
        var dumpCaptured = false;
        _fixture.OnCaptureDump = () => dumpCaptured = true;
        using var sut = _fixture.GetSut();

        // Act
        sut.CheckMemoryUsage();

        // Assert
        dumpCaptured.Should().BeFalse();
    }

    [Fact]
    public void CheckMemoryUsage_TriggeredNotDebounced_Captures()
    {
        // Arrange
        _fixture.Options.EnableHeapDumps(
            AlwaysTrigger,
            Debouncer.PerApplicationLifetime(int.MaxValue) // never debounce
        );
        var dumpCaptured = false;
        _fixture.OnCaptureDump = () => dumpCaptured = true;
        using var sut = _fixture.GetSut();

        // Act
        sut.CheckMemoryUsage();

        // Assert
        dumpCaptured.Should().BeTrue();
    }

    [Fact]
    public void CaptureMemoryDump_DisableFileWrite_DoesNotCapture()
    {
        // Arrange
        _fixture.Options.EnableHeapDumps(AlwaysTrigger);
        _fixture.Options.DisableFileWrite = true;
        using var sut = _fixture.GetSut();
        var processRunner = Substitute.For<Action<string>>();

        // Act
        sut.CaptureMemoryDump(processRunner);

        // Assert
        _fixture.Options.ReceivedLogDebug("File write has been disabled via the options. Unable to create memory dump.");
        processRunner.DidNotReceive().Invoke(Arg.Any<string>());
    }

    [Fact]
    public void CaptureMemoryDump_UnresolvedDumpLocation_DoesNotCapture()
    {
        // Arrange
        _fixture.Options.EnableHeapDumps(AlwaysTrigger);
        _fixture.Options.FileSystem = Substitute.For<IFileSystem>();
        _fixture.Options.FileSystem.CreateDirectory(Arg.Any<string>()).Returns(false);
        using var sut = _fixture.GetSut();
        var processRunner = Substitute.For<Action<string>>();

        // Act
        sut.CaptureMemoryDump(processRunner);

        // Assert
        processRunner.DidNotReceive().Invoke(Arg.Any<string>());
    }

    [Fact]
    public void CaptureMemoryDump_CapturesDump()
    {
        // Arrange
        _fixture.Options.EnableHeapDumps(AlwaysTrigger);
        _fixture.Options.FileSystem = new FakeFileSystem();
        using var sut = _fixture.GetSut();
        var processRunner = Substitute.For<Action<string>>();

        // Act
        sut.CaptureMemoryDump(processRunner);

        // Assert
        processRunner.Received(1).Invoke(Arg.Any<string>());
    }

    [Fact]
    public void CaptureMemoryDump_PassesDumpFilePathToRunner()
    {
        // Arrange
        _fixture.Options.EnableHeapDumps(AlwaysTrigger);
        _fixture.Options.FileSystem = new FakeFileSystem();
        using var sut = _fixture.GetSut();
        string received = string.Empty;
        void Runner(string arg) => received = arg;

        // Act
        sut.CaptureMemoryDump(Runner);

        // Assert - the runner gets the bare file path (no shell command line to quote)
        received.Should().EndWith(".gcdump");
        received.Should().NotContain("dotnet-gcdump");
    }

    [Fact]
    public void TryGetDumpLocation_DirectoryCreationFails_ReturnsNull()
    {
        // Arrange
        _fixture.Options.EnableHeapDumps(AlwaysTrigger);
        _fixture.Options.FileSystem = Substitute.For<IFileSystem>();
        _fixture.Options.FileSystem.CreateDirectory(Arg.Any<string>()).Returns(false);
        using var sut = _fixture.GetSut();

        // Act
        var result = sut.TryGetDumpLocation();

        // Assert
        result.Should().BeNull();
        _fixture.Options.FileSystem.Received().CreateDirectory(Arg.Any<string>());
        _fixture.Options.FileSystem.DidNotReceive().FileExists(Arg.Any<string>());
        _fixture.Options.ReceivedLogWarning("Failed to create a directory for memory dump ({0}).", Arg.Any<string>());
    }

    [Fact]
    public void TryGetDumpLocation_DumpFileExists_ReturnsNull()
    {
        // Arrange
        _fixture.Options.EnableHeapDumps(AlwaysTrigger);
        _fixture.Options.FileSystem = Substitute.For<IFileSystem>();
        _fixture.Options.FileSystem.CreateDirectory(Arg.Any<string>()).Returns(true);
        _fixture.Options.FileSystem.FileExists(Arg.Any<string>()).Returns(true);
        using var sut = _fixture.GetSut();

        // Act
        var result = sut.TryGetDumpLocation();

        // Assert
        result.Should().BeNull();
        _fixture.Options.FileSystem.Received().CreateDirectory(Arg.Any<string>());
        _fixture.Options.FileSystem.Received().FileExists(Arg.Any<string>());
        _fixture.Options.ReceivedLogWarning("Duplicate dump file detected.");
    }

    [Fact]
    public void TryGetDumpLocation_Exception_LogsError()
    {
        // Arrange
        _fixture.Options.EnableHeapDumps(AlwaysTrigger);
        _fixture.Options.FileSystem = Substitute.For<IFileSystem>();
        _fixture.Options.FileSystem.CreateDirectory(Arg.Any<string>()).Throws(_ => new Exception());
        using var sut = _fixture.GetSut();

        // Act
        var result = sut.TryGetDumpLocation();

        // Assert
        result.Should().BeNull();
        _fixture.Options.ReceivedLogError(Arg.Any<Exception>(), "Failed to resolve appropriate memory dump location.");
    }

    [Fact]
    public void TryGetDumpLocation_ReturnsFilePath()
    {
        // Arrange
        _fixture.Options.EnableHeapDumps(AlwaysTrigger);
        _fixture.Options.FileSystem = new FakeFileSystem();
        using var sut = _fixture.GetSut();

        // Act
        var result = sut.TryGetDumpLocation();

        // Assert
        result.Should().NotBeNull();
    }
}
#endif
