using Sentry.Extensibility;
using Sentry.Internal.Extensions;

namespace Sentry.Internal;

internal static class InstallationIdHelper
{
    private static readonly string ProcessInstallationId = Guid.NewGuid().ToString();

    public static string GetInstallationId(SentryOptions options)
    {
        var id = TryGetPersistentInstallationId(options) ?? ProcessInstallationId;
        options.LogDebug("Resolved installation ID '{0}'.", id);
        return id;
    }

    private static string? TryGetPersistentInstallationId(SentryOptions options)
    {
        if (options.DisableFileWrite)
        {
            options.LogDebug("File write has been disabled via the options. Skipping trying to get persistent installation ID.");
            return null;
        }

        try
        {
#if ANDROID || (__IOS__ && !__MACCATALYST__)
            // The OS can empty the cache directory, which would give the same user a new installation ID
            var rootPath = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
#else
            var rootPath = options.CacheDirectoryPath ??
                           Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
#endif
            var directoryPath = Path.Combine(rootPath, "Sentry", options.Dsn!.GetHashString());
            var fileSystem = options.FileSystem;

            if (!fileSystem.CreateDirectory(directoryPath))
            {
                options.LogDebug("Failed to create a directory for installation ID file ({0}).", directoryPath);
                return null;
            }

            options.LogDebug("Created directory for installation ID file ({0}).", directoryPath);

            var filePath = Path.Combine(directoryPath, ".installation");

            // Read installation ID stored in a file
            if (fileSystem.FileExists(filePath))
            {
                var storedId = fileSystem.ReadAllTextFromFile(filePath);
                if (!string.IsNullOrWhiteSpace(storedId))
                {
                    return storedId;
                }
            }
            options.LogDebug("File containing installation ID does not exist or is empty ({0}).", filePath);

            // Generate new installation ID and store it in a file
            var id = Guid.NewGuid().ToString();
            if (!fileSystem.WriteAllTextToFile(filePath, id))
            {
                options.LogDebug("Failed to write Installation ID to file ({0}).", filePath);
                return null;
            }

            options.LogDebug("Saved installation ID '{0}' to file '{1}'.", id, filePath);
            return id;
        }
        // If there's no write permission or the platform doesn't support this, we handle
        // and let the next installation id strategy kick in
        catch (Exception ex)
        {
            options.LogError(ex, "Failed to resolve persistent installation ID.");
            return null;
        }
    }
}
