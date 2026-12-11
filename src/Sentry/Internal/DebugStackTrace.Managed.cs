using Sentry.Extensibility;
using Sentry.Internal.Extensions;
using Sentry.Internal.ILSpy;
using Sentry.Protocol;

namespace Sentry.Internal;

internal partial class DebugStackTrace
{
    // Debug images referenced by frames in this StackTrace
    private readonly Dictionary<Guid, int> _debugImageIndexByModule = new();
    private const int DebugImageMissing = -1;

    /// <summary>
    /// Default the implementation of CreateFrame.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026: RequiresUnreferencedCode", Justification = AotHelper.AvoidAtRuntime)]
    private SentryStackFrame? TryCreateManagedFrame(IStackFrame stackFrame)
    {
        if (stackFrame.GetMethod() is not { } method)
        {
            return null;
        }

        const string unknownRequiredField = "(unknown)";
        var frame = new SentryStackFrame
        {
            Module = method.DeclaringType?.FullName ?? unknownRequiredField,
            Package = method.DeclaringType?.Assembly.FullName
        };

        frame.Function = method.Name;

        if (stackFrame.Frame is EnhancedStackFrame enhancedStackFrame)
        {
            var stringBuilder = new StringBuilder();
            frame.Function = enhancedStackFrame.MethodInfo.Append(stringBuilder, false).ToString();

            if (enhancedStackFrame.MethodInfo.DeclaringType is { } declaringType)
            {
                stringBuilder.Clear();
                stringBuilder.AppendTypeDisplayName(declaringType);

                // Ben.Demystifier doesn't always include the namespace, even when fullName==true.
                // It's important that the module name always be fully qualified, so that in-app frame
                // detection works correctly.
                var module = stringBuilder.ToString();
                frame.Module = declaringType.Namespace is { } ns && !module.StartsWith(ns)
                    ? $"{ns}.{module}"
                    : module;
            }
        }

        // Originally we didn't skip methods from dynamic assemblies, so not to break compatibility:
        if (_options.StackTraceMode != StackTraceMode.Original && method.Module.Assembly.IsDynamic)
        {
            frame.InApp = false;
        }

        if (AddManagedModuleDebugImage(method.Module) is { } moduleIdx && moduleIdx != DebugImageMissing)
        {
            frame.AddressMode = GetRelativeAddressMode(moduleIdx);

            try
            {
                var token = method.MetadataToken;
                // The top byte is the token type, the lower three bytes are the record id.
                // See: https://docs.microsoft.com/en-us/previous-versions/dotnet/netframework-4.0/ms404456(v=vs.100)#metadata-token-structure
                var tokenType = token & 0xff000000;
                // See https://docs.microsoft.com/en-us/dotnet/framework/unmanaged-api/metadata/cortokentype-enumeration
                if (tokenType == 0x06000000) // CorTokenType.mdtMethodDef
                {
                    frame.FunctionId = token & 0x00ffffff;
                }
            }
            catch (InvalidOperationException)
            {
                // method.MetadataToken may throw
                // see https://learn.microsoft.com/en-us/dotnet/api/system.reflection.memberinfo.metadatatoken?view=net-6.0
                _options.LogDebug("Could not get MetadataToken for stack frame {0} from {1}", frame.Function, method.Module.GetNameOrScopeName());
            }
        }

        if (stackFrame.GetFileName() is { } frameFileName)
        {
            if (AttributeReader.TryGetProjectDirectory(method.Module.Assembly) is { } projectPath
                && frameFileName.StartsWith(projectPath, StringComparison.OrdinalIgnoreCase))
            {
                frame.AbsolutePath = frameFileName;
                frameFileName = frameFileName[projectPath.Length..];
            }
            frame.FileName = frameFileName;
        }

        return frame;
    }

    [UnconditionalSuppressMessage("SingleFile", "IL3002: calling members marked with 'RequiresAssemblyFilesAttribute'", Justification = AotHelper.AvoidAtRuntime)]
    private static PEReader? TryReadAssemblyFromDisk(Module module, SentryOptions options, out string? assemblyName)
    {
        try
        {
            var location = module.FullyQualifiedName is { } name and not ModuleExtensions.UnknownLocation ? name : null;
            if (options.AssemblyReader is { } reader)
            {
                // CoreCLR on Android loads assemblies from the APK, so they have no location
                assemblyName = location ?? module.ScopeName;
                return reader.Invoke(assemblyName);
            }
            if (location is null)
            {
                // When publishing as a single file or compiling AOT FullyQualifiedName will be null. This logic
                // compensates for the UnconditionalSuppressMessage attribute applied to this method.
                assemblyName = null;
                return null;
            }
            assemblyName = location;

            if (options.FileSystem.FileExists(assemblyName))
            {
                var assembly = options.FileSystem.OpenFileForReading(assemblyName);
                return new PEReader(assembly);
            }
        }
        catch (Exception e)
        {
            options.LogDebug("Failed to read assembly for module '{0}': {1}", module.GetNameOrScopeName(), e.Message);
        }
        assemblyName = null;
        return null;
    }

    private int? AddManagedModuleDebugImage(Module module)
    {
        var id = module.ModuleVersionId;
        if (_debugImageIndexByModule.TryGetValue(id, out var idx))
        {
            return idx;
        }

        var debugImage = GetManagedModuleDebugImage(module, _options);
        if (debugImage == null)
        {
            // don't try to resolve again
            _debugImageIndexByModule.Add(id, DebugImageMissing);
            return null;
        }

        idx = DebugImages.Count;
        DebugImages.Add(debugImage);
        _debugImageIndexByModule.Add(id, idx);

        return idx;
    }

    internal static DebugImage? GetManagedModuleDebugImage(Module module, SentryOptions options)
    {
        // Try to get it from disk (most common use case)
        var moduleName = module.GetNameOrScopeName();
        using var peDiskReader = TryReadAssemblyFromDisk(module, options, out var assemblyName);
        if (peDiskReader is not null)
        {
            if (peDiskReader.TryGetPEDebugImageData().ToDebugImage(assemblyName, module.ModuleVersionId) is not { } debugImage)
            {
                options.LogInfo("Skipping debug image for module '{0}' because the Debug ID couldn't be determined", moduleName);
                return null;
            }

            options.LogDebug("Got debug image for '{0}' having Debug ID: {1}", moduleName, debugImage.DebugId);
            return debugImage;
        }

#if NET5_0_OR_GREATER && PLATFORM_NEUTRAL
        // Maybe we're dealing with a single file assembly
        // https://github.com/getsentry/sentry-dotnet/issues/2362
        try
        {
            if (SingleFileApp.MainModule.IsBundle())
            {
                if (SingleFileApp.MainModule?.GetDebugImage(module) is not { } embeddedDebugImage)
                {
                    options.LogInfo("Skipping embedded debug image for module '{0}' because the Debug ID couldn't be determined", moduleName);
                    return null;
                }

                options.LogDebug("Got embedded debug image for '{0}' having Debug ID: {1}", moduleName, embeddedDebugImage.DebugId);
                return embeddedDebugImage;
            }
        }
        catch (PlatformNotSupportedException)
        {
            // Thrown by Blazor WASM (and possibly other platforms).
        }
#endif

        // Finally, admit defeat
        options.LogDebug("Skipping debug image for module '{0}' because assembly wasn't found: '{1}'",
            moduleName, assemblyName);
        return null;
    }
}
