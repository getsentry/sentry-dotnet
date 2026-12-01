using Sentry.Extensibility;
using Sentry.Internal;

namespace Sentry.Cocoa;

internal static class CocoaDeviceLogAttributes
{
    public static IReadOnlyList<KeyValuePair<string, string>> Create(IDiagnosticLogger? logger)
    {
        try
        {
            if (CocoaEventProcessor.GetNativeContexts() is not { } contexts)
            {
                return [];
            }

            contexts.Device.Brand = "Apple";
            return DeviceLogAttributes.Create(contexts.OperatingSystem, contexts.Device);
        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "Error getting Cocoa device attributes for logs.");
            return [];
        }
    }
}
