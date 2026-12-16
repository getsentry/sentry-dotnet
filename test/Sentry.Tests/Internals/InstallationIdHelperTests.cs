using System.IO.Abstractions.TestingHelpers;

namespace Sentry.Tests.Internals;

public class InstallationIdHelperTests
{
    private class Fixture : IDisposable
    {
        private readonly TempDirectory _cacheDirectory;

        public IDiagnosticLogger Logger { get; }

        public SentryOptions Options { get; }

        public Fixture(Action<SentryOptions> configureOptions = null)
        {
            Logger = Substitute.For<IDiagnosticLogger>();

            _cacheDirectory = new TempDirectory();

            Options = new SentryOptions
            {
                Dsn = ValidDsn,
                CacheDirectoryPath = _cacheDirectory.Path,
                Release = "test",
                Debug = true,
                DiagnosticLogger = Logger,
                // This keeps all writing-to-file operations in memory instead of actually writing to disk
                FileSystem = new FakeFileSystem()
            };

            configureOptions?.Invoke(Options);
        }

        public InstallationIdHelper GetSut() => new(Options);

        public string WriteInstallationIdFile(string contents)
        {
            var directoryPath = Path.Combine(
#if ANDROID || (__IOS__ && !__MACCATALYST__)
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
#else
                Options.CacheDirectoryPath!,
#endif
                "Sentry",
                Options.Dsn!.GetHashString());
            var filePath = Path.Combine(directoryPath, ".installation");
            Options.FileSystem.CreateDirectory(directoryPath);
            Options.FileSystem.WriteAllTextToFile(filePath, contents);
            return filePath;
        }

        public void Dispose() => _cacheDirectory.Dispose();
    }

    private readonly Fixture _fixture = new();

    [Fact]
    public void TryGetInstallationId_CannotStoreId_UsesRandomIdForTheLifeOfTheProcess()
    {
        // Arrange
        var failingFileSystem = Substitute.For<IFileSystem>();
        failingFileSystem.CreateDirectory(Arg.Any<string>()).Returns(true);
        failingFileSystem.WriteAllTextToFile(Arg.Any<string>(), Arg.Any<string>()).Returns(false);
        using var fileWriteDisabled = new Fixture(o => o.DisableFileWrite = true);
        using var fileWriteFails = new Fixture(o => o.FileSystem = failingFileSystem);

        // Act
        var installationId1 = fileWriteDisabled.GetSut().TryGetInstallationId();
        var installationId2 = fileWriteFails.GetSut().TryGetInstallationId();

        // Assert
        Guid.TryParse(installationId1, out _).Should().BeTrue();
        installationId2.Should().Be(installationId1);
    }

    [Fact]
    public void TryGetInstallationId_IdFileExists_ReturnsStoredId()
    {
        // Arrange
        _fixture.WriteInstallationIdFile("stored-id");

        // Act
        var installationId = _fixture.GetSut().TryGetInstallationId();

        // Assert
        installationId.Should().Be("stored-id");
    }

    [Fact]
    public void TryGetInstallationId_IdFileEmpty_StoresNewId()
    {
        // Arrange
        var filePath = _fixture.WriteInstallationIdFile("");

        // Act
        var installationId = _fixture.GetSut().TryGetInstallationId();

        // Assert
        Guid.TryParse(installationId, out _).Should().BeTrue();
        _fixture.Options.FileSystem.ReadAllTextFromFile(filePath).Should().Be(installationId);
    }

    [Fact]
    public void TryGetInstallationId_CachesInstallationId()
    {
        // Arrange
        _fixture.Logger.IsEnabled(Arg.Any<SentryLevel>()).Returns(true);
        var installationIdHelper = _fixture.GetSut();

        // Act
        var installationId1 = installationIdHelper.TryGetInstallationId();

        // Assert
        installationId1.Should().NotBeNullOrWhiteSpace();
        _fixture.Logger.Received(1).Log(SentryLevel.Debug, "Resolved installation ID '{0}'.", null, Arg.Any<string>());

        // Arrange
        _fixture.Logger.ClearReceivedCalls();

        // Act
        var installationId2 = installationIdHelper.TryGetInstallationId();

        // Assert
        installationId2.Should().Be(installationId1);
        _fixture.Logger.Received(0).Log(SentryLevel.Debug, "Resolved installation ID '{0}'.", null, Arg.Any<string>());
    }
}
