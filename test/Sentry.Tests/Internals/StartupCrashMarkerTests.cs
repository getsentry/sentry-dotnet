namespace Sentry.Tests.Internals;

public class StartupCrashMarkerTests
{
    private readonly SentryOptions _options;
    private long _timestamp = Stopwatch.GetTimestamp();

    public StartupCrashMarkerTests(ITestOutputHelper output)
    {
        _options = new SentryOptions
        {
            Dsn = ValidDsn,
            Debug = true,
            DiagnosticLogger = new TestOutputDiagnosticLogger(output),
            CacheDirectoryPath = "/cache",
            FileSystem = new FakeFileSystem()
        };
    }

    private string MarkerPath =>
        Path.Combine(_options.TryGetProcessSpecificCacheDirectoryPath()!, StartupCrashMarker.FileName);

    private StartupCrashMarker GetSut() => new(_options, () => _timestamp);

    private void Crash(StartupCrashMarker sut, TimeSpan afterInit)
    {
        sut.StartDetection();
        _timestamp += (long)(afterInit.TotalSeconds * Stopwatch.Frequency);
        sut.WriteIfStartupCrash();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2000)]
    public void WriteIfStartupCrash_WithinTwoSecondsOfInit_WritesMarker(int millisecondsAfterInit)
    {
        // Act
        Crash(GetSut(), TimeSpan.FromMilliseconds(millisecondsAfterInit));

        // Assert
        _options.FileSystem.FileExists(MarkerPath).Should().BeTrue();
    }

    [Fact]
    public void WriteIfStartupCrash_MoreThanTwoSecondsAfterInit_DoesNotWriteMarker()
    {
        // Act
        Crash(GetSut(), TimeSpan.FromMilliseconds(2001));

        // Assert
        _options.FileSystem.FileExists(MarkerPath).Should().BeFalse();
    }

    [Fact]
    public void WriteIfStartupCrash_DetectionNotStarted_DoesNotWriteMarker()
    {
        // Act
        GetSut().WriteIfStartupCrash();

        // Assert
        _options.FileSystem.FileExists(MarkerPath).Should().BeFalse();
    }

    [Fact]
    public void WriteIfStartupCrash_FileWriteDisabled_DoesNotTouchFileSystem()
    {
        // Arrange
        _options.DisableFileWrite = true;
        _options.FileSystem = Substitute.For<IFileSystem>();

        // Act
        Crash(GetSut(), TimeSpan.Zero);

        // Assert
        _options.FileSystem.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public void WriteIfStartupCrash_NoCacheDirectory_DoesNotTouchFileSystem()
    {
        // Arrange
        _options.CacheDirectoryPath = null;
        _options.FileSystem = Substitute.For<IFileSystem>();

        // Act
        Crash(GetSut(), TimeSpan.Zero);

        // Assert
        _options.FileSystem.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public void WriteIfStartupCrash_FileSystemThrows_DoesNotThrow()
    {
        // Arrange
        _options.FileSystem = Substitute.For<IFileSystem>();
        _options.FileSystem.CreateDirectory(Arg.Any<string>()).Throws(new IOException("Disk full"));

        // Act
        var act = () => Crash(GetSut(), TimeSpan.Zero);

        // Assert
        act.Should().NotThrow();
        _options.FileSystem.Received(1).CreateDirectory(Arg.Any<string>());
    }

    [Fact]
    public void TryClear_MarkerExists_DeletesItAndReturnsTrue()
    {
        // Arrange
        Crash(GetSut(), TimeSpan.Zero);

        // Act
        var cleared = GetSut().TryClear();

        // Assert
        cleared.Should().BeTrue();
        _options.FileSystem.FileExists(MarkerPath).Should().BeFalse();
    }

    [Fact]
    public void TryClear_NoMarker_ReturnsFalse()
    {
        GetSut().TryClear().Should().BeFalse();
    }

    [Fact]
    public void TryClear_NoCacheDirectory_ReturnsFalse()
    {
        // Arrange
        _options.CacheDirectoryPath = null;

        // Act
        var cleared = GetSut().TryClear();

        // Assert
        cleared.Should().BeFalse();
    }

    [Fact]
    public void TryClear_MarkerCannotBeDeleted_StillReturnsTrue()
    {
        // Arrange
        _options.FileSystem = Substitute.For<IFileSystem>();
        _options.FileSystem.FileExists(MarkerPath).Returns(true);
        _options.FileSystem.DeleteFile(MarkerPath).Throws(new IOException("File is locked"));

        // Act
        var cleared = GetSut().TryClear();

        // Assert
        cleared.Should().BeTrue();
    }
}
