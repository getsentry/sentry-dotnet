#if NET8_0_OR_GREATER
using Sentry.Extensibility;
using Sentry.Protocol;

namespace Sentry.Internal;

internal partial class DebugStackTrace
{
    internal Dictionary<long, DebugImage>? NativeDebugImages { get; set; }
    private HashSet<long> _usedNativeDebugImages = new();

    private static readonly Regex RegexNativeAOTInfo = new(@"^(.+)\.([^.]+\(.*\)) ?\+ ?0x",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// Native AOT implementation of CreateFrame.
    /// Native frames have only limited method information at runtime (and even that can be disabled).
    ///  We try to parse that and also add addresses for server-side symbolication.
    /// </summary>
    private SentryStackFrame? TryCreateNativeAOTFrame(IStackFrame stackFrame)
    {
        if (!stackFrame.HasNativeImage())
        {
            return null;
        }

        _options.LogDebug("Attempting to get debug image for native AOT Frame");
        var imageAddress = stackFrame.GetNativeImageBase();
        SentryStackFrame frame;
#if NET9_0_OR_GREATER
        if (stackFrame.GetDiagnosticMethodInfo() is { } methodInfo)
        {
            frame = new SentryStackFrame
            {
                Module = methodInfo.DeclaringTypeName,
                Function = methodInfo.Name,
                Package = methodInfo.DeclaringAssemblyName
            };
        }
        else
#endif
        {
            frame = ParseNativeAOTToString(stackFrame.ToString());
        }

        if (stackFrame.GetFileName() is { Length: > 0 } frameFileName)
        {
            frame.FileName = frameFileName;
        }
        frame.ImageAddress = imageAddress;
        frame.InstructionAddress = stackFrame.GetNativeIP();

#if __ANDROID__
        NativeDebugImages ??= _options is { InitNativeSdks: true, Native.EnableNdk: true }
            ? Sentry.Android.NativeDebugImages.Load(_options.DiagnosticLogger)
            : new();
#elif __IOS__ || MACCATALYST
        NativeDebugImages ??= Sentry.Cocoa.C.LoadDebugImages(_options.DiagnosticLogger);
#else
        if (!SentryNative.IsAvailable)
        {
            NativeDebugImages ??= new();
        }
        NativeDebugImages ??= Sentry.Native.C.LoadDebugImages(_options.DiagnosticLogger);
#endif

        if (!_usedNativeDebugImages.Contains(imageAddress) && NativeDebugImages.TryGetValue(imageAddress, out var debugImage))
        {
            _usedNativeDebugImages.Add(imageAddress);
            DebugImages.Add(debugImage);
        }

        return frame;
    }

    // Fallback for .NET 8 where Native AOT only exposed method info at runtime via ToString()
    // (DiagnosticMethodInfo was added in .NET 9: https://github.com/dotnet/runtime/issues/92869).
    // On .NET 11+, StackFrame.ToString() only outputs the method name without declaring type or offset
    // (https://github.com/dotnet/runtime/pull/122227).
    internal static SentryStackFrame ParseNativeAOTToString(string info)
    {
        var frame = new SentryStackFrame();
        var match = RegexNativeAOTInfo.Match(info);
        if (match is { Success: true, Groups.Count: 3 })
        {
            frame.Module = match.Groups[1].Value;
            frame.Function = match.Groups[2].Value;
        }
        return frame;
    }
}
#endif
