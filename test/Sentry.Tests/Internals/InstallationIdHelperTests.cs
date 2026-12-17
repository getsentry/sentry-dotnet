namespace Sentry.Tests.Internals;

public class InstallationIdHelperTests
{
    private class Fixture : IDisposable
    {
        private readonly TempDirectory _cacheDirectory;

        public SentryOptions Options { get; }

        public Fixture(Action<SentryOptions> configureOptions = null)
        {
            _cacheDirectory = new TempDirectory();

            Options = new SentryOptions
            {
                Dsn = ValidDsn,
                CacheDirectoryPath = _cacheDirectory.Path,
                Release = "test",
                Debug = true,
                DiagnosticLogger = Substitute.For<IDiagnosticLogger>(),
                // This keeps all writing-to-file operations in memory instead of actually writing to disk
                FileSystem = new FakeFileSystem()
            };

            configureOptions?.Invoke(Options);
        }

        public string GetInstallationId() => InstallationIdHelper.GetInstallationId(Options);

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
    public void GetInstallationId_CannotStoreId_UsesRandomIdForTheLifeOfTheProcess()
    {
        // Arrange
        var failingFileSystem = Substitute.For<IFileSystem>();
        failingFileSystem.CreateDirectory(Arg.Any<string>()).Returns(true);
        failingFileSystem.WriteAllTextToFile(Arg.Any<string>(), Arg.Any<string>()).Returns(false);
        using var fileWriteDisabled = new Fixture(o => o.DisableFileWrite = true);
        using var fileWriteFails = new Fixture(o => o.FileSystem = failingFileSystem);

        // Act
        var installationId1 = fileWriteDisabled.GetInstallationId();
        var installationId2 = fileWriteFails.GetInstallationId();

        // Assert
        Guid.TryParse(installationId1, out _).Should().BeTrue();
        installationId2.Should().Be(installationId1);
    }

    [Fact]
    public void GetInstallationId_IdFileExists_ReturnsStoredId()
    {
        // Arrange
        _fixture.WriteInstallationIdFile("stored-id");

        // Act
        var installationId = _fixture.GetInstallationId();

        // Assert
        installationId.Should().Be("stored-id");
    }

    [Fact]
    public void GetInstallationId_IdFileEmpty_StoresNewId()
    {
        // Arrange
        var filePath = _fixture.WriteInstallationIdFile("");

        // Act
        var installationId = _fixture.GetInstallationId();

        // Assert
        Guid.TryParse(installationId, out _).Should().BeTrue();
        _fixture.Options.FileSystem.ReadAllTextFromFile(filePath).Should().Be(installationId);
    }
}
