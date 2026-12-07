using Sentry.Extensibility;
using Sentry.Internal;
using Sentry.Internal.Extensions;
using Sentry.Protocol;

namespace Sentry.Native;

/// <summary>
/// P/Invoke to `sentry-native` functions.
/// </summary>
/// <see href="https://github.com/getsentry/sentry-native"/>
internal static class C
{
    internal static void SetValueIfNotNull(sentry_value_t obj, string key, string? value)
    {
        if (value is not null)
        {
            _ = sentry_value_set_by_key(obj, key, sentry_value_new_string(value));
        }
    }

    internal static void SetValueIfNotNull(sentry_value_t obj, string key, int? value)
    {
        if (value.HasValue)
        {
            _ = sentry_value_set_by_key(obj, key, sentry_value_new_int32(value.Value));
        }
    }

    internal static void SetValueIfNotNull(sentry_value_t obj, string key, bool? value)
    {
        if (value.HasValue)
        {
            _ = sentry_value_set_by_key(obj, key, sentry_value_new_bool(value.Value ? 1 : 0));
        }
    }

    internal static void SetValueIfNotNull(sentry_value_t obj, string key, double? value)
    {
        if (value.HasValue)
        {
            _ = sentry_value_set_by_key(obj, key, sentry_value_new_double(value.Value));
        }
    }

    internal static sentry_value_t? GetValueOrNul(sentry_value_t obj, string key)
    {
        var cValue = sentry_value_get_by_key(obj, key);
        return sentry_value_is_null(cValue) == 0 ? cValue : null;
    }

    internal static string? GetValueString(sentry_value_t obj, string key)
    {
        if (GetValueOrNul(obj, key) is { } cValue)
        {
            var cString = sentry_value_as_string(cValue);
            if (cString != IntPtr.Zero)
            {
                return Marshal.PtrToStringAnsi(cString);
            }
        }
        return null;
    }

    internal static int? GetValueInt(sentry_value_t obj, string key)
    {
        if (GetValueOrNul(obj, key) is { } cValue)
        {
            return sentry_value_as_int32(cValue);
        }
        return null;
    }

    internal static double? GetValueDouble(sentry_value_t obj, string key)
    {
        if (GetValueOrNul(obj, key) is { } cValue)
        {
            return sentry_value_as_double(cValue);
        }
        return null;
    }

    public static bool Init(SentryOptions options)
    {
        NativeHttpClient.DefaultOptions = options;
        var cOptions = sentry_options_new();

        // Note: DSN is not null because options.IsValid() must have returned true for this to be called.
        sentry_options_set_dsn(cOptions, options.Dsn!);

        var defaults = options.ScopeDefaults;
        if (defaults.Release is { } release)
        {
            options.DiagnosticLogger?.LogDebug("Setting Release: {0}", release);
            sentry_options_set_release(cOptions, release);
        }

        options.DiagnosticLogger?.LogDebug("Setting Environment: {0}", defaults.Environment);
        sentry_options_set_environment(cOptions, defaults.Environment);

        options.DiagnosticLogger?.LogDebug("Setting Debug: {0}", options.Debug);
        sentry_options_set_debug(cOptions, options.Debug ? 1 : 0);

        if (options.SampleRate.HasValue)
        {
            options.DiagnosticLogger?.LogDebug("Setting Sample Rate: {0}", options.SampleRate.Value);
            sentry_options_set_sample_rate(cOptions, options.SampleRate.Value);
        }

        // for the sentry-crash daemon of the native backend
        // Stryker disable once all : only runs with sentry-native
        if (options.HttpProxy is WebProxy { Address: { } address } proxy)
        {
            options.DiagnosticLogger?.LogDebug("Setting Proxy: {0}", address);
            sentry_options_set_proxy(cOptions, GetProxyUrl(address, proxy.Credentials));
        }

        // Stryker disable once all : only runs in JIT apps with Sentry.Native
        if (SentryNative.SharedLibrary != IntPtr.Zero)
        {
            // the shared library can't link against the sentry_transport_new_default() that Native AOT apps export
            options.DiagnosticLogger?.LogDebug("Setting the native transport");
            sentry_options_set_transport(cOptions, NativeHttpClient.CreateTransport(options));

            // CoreCLR handles managed faults in its signal handlers, which sentry-native must chain to first.
            // The function is Linux-only, so a DllImport would break Native AOT links on other platforms.
            if (System.OperatingSystem.IsLinux() &&
                NativeLibrary.TryGetExport(SentryNative.SharedLibrary, "sentry_options_set_handler_strategy", out var setHandlerStrategy))
            {
                options.DiagnosticLogger?.LogDebug("Setting the native handler strategy to chain at start");
                unsafe
                {
                    // SENTRY_HANDLER_STRATEGY_CHAIN_AT_START
                    ((delegate* unmanaged<IntPtr, int, void>)setHandlerStrategy)(cOptions, 1);
                }
            }

            // sentry-native looks for sentry-crash next to the executable, but unpublished apps load the package's native files from runtimes/<rid>/native
            if (GetHandlerPath(options.FileSystem, AppContext.GetData("NATIVE_DLL_SEARCH_DIRECTORIES") as string) is { } handlerPath)
            {
                if (System.OperatingSystem.IsWindows())
                {
                    options.DiagnosticLogger?.LogDebug("Setting native HandlerPath on Windows: {0}", handlerPath);
                    sentry_options_set_handler_pathw(cOptions, handlerPath);
                }
                else
                {
                    options.DiagnosticLogger?.LogDebug("Setting native HandlerPath: {0}", handlerPath);
                    sentry_options_set_handler_path(cOptions, handlerPath);
                }
            }
        }

        // Disabling the native in favor of the C# layer for now
        options.DiagnosticLogger?.LogDebug("Disabling native auto session tracking");
        sentry_options_set_auto_session_tracking(cOptions, 0);

        var dir = GetCacheDirectory(options);
        if (System.OperatingSystem.IsWindows())
        {
            options.DiagnosticLogger?.LogDebug("Setting native CacheDirectoryPath on Windows: {0}", dir);
            sentry_options_set_database_pathw(cOptions, dir);
        }
        else
        {
            options.DiagnosticLogger?.LogDebug("Setting native CacheDirectoryPath: {0}", dir);
            sentry_options_set_database_path(cOptions, dir);
        }

        if (options.DiagnosticLogger is null)
        {
            _logger?.LogDebug("Unsetting the current native logger");
            _logger = null;
        }
        else
        {
            options.DiagnosticLogger.LogDebug($"{(_logger is null ? "Setting a" : "Replacing the")} native logger");
            _logger = options.DiagnosticLogger;
            unsafe
            {
                sentry_options_set_logger(cOptions, &nativeLog, IntPtr.Zero);
            }
        }

        options.DiagnosticLogger?.LogDebug("Initializing sentry native");
        return 0 == sentry_init(cOptions);
    }

    public static void Close() => sentry_close();

    // Call after native init() to check if the application has crashed in the previous run.
    // Because init() consumes the status, a later init() reports no crash, so it must be cached for the current runtime.
    internal static bool HandleCrashedLastRun(SentryOptions options)
    {
        // Stryker disable once all : covered by the Native AOT integration tests
        return sentry_get_crashed_last_run() == 1;
    }

    internal static string GetCacheDirectory(SentryOptions options)
    {
        if (options.CacheDirectoryPath is null)
        {
            // Allow direct file system usage - Not application for Nintendo Switch
#pragma warning disable SN0001
            // same as the default of sentry-native
            return Path.Combine(Directory.GetCurrentDirectory(), ".sentry-native");
#pragma warning restore SN0001
        }
        else
        {
            return Path.Combine(options.CacheDirectoryPath, "SentryNative");
        }
    }

    internal static string GetProxyUrl(Uri address, ICredentials? credentials)
    {
        var url = new UriBuilder(address);
        var credential = credentials as NetworkCredential;
        if (credential?.UserName.Length > 0)
        {
            url.UserName = Uri.EscapeDataString(credential.UserName);
            url.Password = Uri.EscapeDataString(credential.Password);
        }
        return url.Uri.AbsoluteUri;
    }

    internal static string? GetHandlerPath(IFileSystem fileSystem, string? searchDirectories)
    {
        var name = System.OperatingSystem.IsWindows() ? "sentry-crash.exe" : "sentry-crash";
        return searchDirectories?
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(dir => Path.Combine(dir, name))
            .FirstOrDefault(fileSystem.FileExists);
    }

    [DllImport("sentry-native")]
    internal static extern sentry_value_t sentry_value_new_object();

    [DllImport("sentry-native")]
    internal static extern sentry_value_t sentry_value_new_null();

    [DllImport("sentry-native")]
    internal static extern sentry_value_t sentry_value_new_bool(int value);

    [DllImport("sentry-native")]
    internal static extern sentry_value_t sentry_value_new_double(double value);

    [DllImport("sentry-native")]
    internal static extern sentry_value_t sentry_value_new_int32(int value);

    [DllImport("sentry-native")]
    internal static extern sentry_value_t sentry_value_new_string(string value);

    [DllImport("sentry-native")]
    internal static extern sentry_value_t sentry_value_new_breadcrumb(string? type, string? message);

    [DllImport("sentry-native")]
    internal static extern int sentry_value_set_by_key(sentry_value_t value, string k, sentry_value_t v);

    internal static bool IsNull(sentry_value_t value) => sentry_value_is_null(value) != 0;

    [DllImport("sentry-native")]
    internal static extern int sentry_value_is_null(sentry_value_t value);

    [DllImport("sentry-native")]
    internal static extern int sentry_value_as_int32(sentry_value_t value);

    [DllImport("sentry-native")]
    internal static extern double sentry_value_as_double(sentry_value_t value);

    [DllImport("sentry-native")]
    internal static extern IntPtr sentry_value_as_string(sentry_value_t value);

    [DllImport("sentry-native")]
    internal static extern UIntPtr sentry_value_get_length(sentry_value_t value);

    [DllImport("sentry-native")]
    internal static extern sentry_value_t sentry_value_get_by_index(sentry_value_t value, UIntPtr index);

    [DllImport("sentry-native")]
    internal static extern sentry_value_t sentry_value_get_by_key(sentry_value_t value, string key);

    [DllImport("sentry-native")]
    internal static extern void sentry_set_context(string key, sentry_value_t value);

    [DllImport("sentry-native")]
    internal static extern void sentry_add_breadcrumb(sentry_value_t breadcrumb);

    [DllImport("sentry-native")]
    internal static extern void sentry_set_tag(string key, string value);

    [DllImport("sentry-native")]
    internal static extern void sentry_remove_tag(string key);

    [DllImport("sentry-native")]
    internal static extern void sentry_set_user(sentry_value_t user);

    [DllImport("sentry-native")]
    internal static extern void sentry_remove_user();

    [DllImport("sentry-native")]
    internal static extern void sentry_set_extra(string key, sentry_value_t value);

    [DllImport("sentry-native")]
    internal static extern void sentry_remove_extra(string key);

    [DllImport("sentry-native")]
    internal static extern void sentry_set_trace(string traceId, string parentSpanId);

    [DllImport("sentry-native")]
    internal static extern void sentry_set_environment(string? environment);

    internal static Dictionary<long, DebugImage> LoadDebugImages(IDiagnosticLogger? logger)
    {
        // It only makes sense to load them once because they're cached on the native side anyway. We could force
        // native to reload the list by calling sentry_clear_modulecache() when a dynamic library is loaded, but
        // there's currently no way for us to know when that should happen.
        DebugImages ??= LoadDebugImagesOnce(logger);
        return DebugImages;
    }

    private static Dictionary<long, DebugImage>? DebugImages;

    private static Dictionary<long, DebugImage> LoadDebugImagesOnce(IDiagnosticLogger? logger)
    {
        logger?.LogDebug("Collecting a list of native debug images.");
        var result = new Dictionary<long, DebugImage>();
        try
        {
            var cList = sentry_get_modules_list();
            try
            {
                if (!IsNull(cList))
                {
                    var len = sentry_value_get_length(cList).ToUInt32();
                    logger?.LogDebug("There are {0} native debug images, parsing the information.", len);
                    for (uint i = 0; i < len; i++)
                    {
                        var cItem = sentry_value_get_by_index(cList, (UIntPtr)i);
                        if (!IsNull(cItem))
                        {
                            // See possible values present in `cItem` in the following files (or their latest versions)
                            // * https://github.com/getsentry/sentry-native/blob/8faa78298da68d68043f0c3bd694f756c0e95dfa/src/modulefinder/sentry_modulefinder_windows.c#L81
                            // * https://github.com/getsentry/sentry-native/blob/8faa78298da68d68043f0c3bd694f756c0e95dfa/src/modulefinder/sentry_modulefinder_windows.c#L24
                            // * https://github.com/getsentry/sentry-native/blob/c5c31e56d36bed37fa5422750a591f44502edb41/src/modulefinder/sentry_modulefinder_linux.c#L465
                            if (GetValueString(cItem, "image_addr") is { } imageAddr && imageAddr.Length > 0)
                            {
                                var imageAddress = imageAddr.ParseHexAsLong();
                                result.Add(imageAddress, new DebugImage()
                                {
                                    CodeFile = GetValueString(cItem, "code_file"),
                                    ImageAddress = imageAddress,
                                    ImageSize = GetValueInt(cItem, "image_size"),
                                    DebugFile = GetValueString(cItem, "debug_file"),
                                    DebugId = GetValueString(cItem, "debug_id"),
                                    CodeId = GetValueString(cItem, "code_id"),
                                    Type = GetValueString(cItem, "type"),
                                });
                            }
                        }
                    }
                }
            }
            finally
            {
                sentry_value_decref(cList);
            }
        }
        catch (Exception e)
        {
            logger?.LogWarning(e, "Error loading the list of debug images");
        }
        return result;
    }

    // Returns a new reference to an immutable, frozen list.
    // The reference must be released with `sentry_value_decref`.
    [DllImport("sentry-native")]
    private static extern sentry_value_t sentry_get_modules_list();

    [DllImport("sentry-native")]
    internal static extern void sentry_value_decref(sentry_value_t value);

    // Mirrors the native `sentry_value_t` union (uint64_t or double).
    // Implemented with a single ulong backing field and BitConverter
    // to reinterpret values, since explicit unions cause issues with
    // Blazor WASM interop generators.
    internal struct sentry_value_t
    {
        private ulong _bits;

        internal ulong Bits
        {
            readonly get => _bits;
            set => _bits = value;
        }

        internal double Double
        {
            readonly get => BitConverter.UInt64BitsToDouble(_bits);
            set => _bits = BitConverter.DoubleToUInt64Bits(value);
        }
    }

    [DllImport("sentry-native")]
    private static extern int sentry_init(IntPtr options);

    [DllImport("sentry-native")]
    private static extern int sentry_close();

    [DllImport("sentry-native")]
    private static extern int sentry_get_crashed_last_run();

    [DllImport("sentry-native")]
    private static extern IntPtr sentry_options_new();

    [DllImport("sentry-native")]
    private static extern void sentry_options_set_dsn(IntPtr options, string dsn);

    [DllImport("sentry-native")]
    private static extern void sentry_options_set_release(IntPtr options, string release);

    [DllImport("sentry-native")]
    private static extern void sentry_options_set_debug(IntPtr options, int debug);

    [DllImport("sentry-native")]
    private static extern void sentry_options_set_environment(IntPtr options, string environment);

    [DllImport("sentry-native")]
    private static extern void sentry_options_set_proxy(IntPtr options, string proxy);

    [DllImport("sentry-native")]
    private static extern void sentry_options_set_sample_rate(IntPtr options, double rate);

    [DllImport("sentry-native")]
    private static extern void sentry_options_set_database_path(IntPtr options, string path);

    [DllImport("sentry-native")]
    private static extern void sentry_options_set_database_pathw(IntPtr options, [MarshalAs(UnmanagedType.LPWStr)] string path);

    [DllImport("sentry-native")]
    private static extern void sentry_options_set_auto_session_tracking(IntPtr options, int debug);

    [DllImport("sentry-native")]
    private static extern unsafe void sentry_options_set_logger(IntPtr options, delegate* unmanaged/*[Cdecl]*/<int, IntPtr, IntPtr, IntPtr, void> logger, IntPtr userData);

    [DllImport("sentry-native")]
    private static extern void sentry_options_set_transport(IntPtr options, IntPtr transport);

    [DllImport("sentry-native")]
    private static extern void sentry_options_set_handler_path(IntPtr options, string path);

    [DllImport("sentry-native")]
    private static extern void sentry_options_set_handler_pathw(IntPtr options, [MarshalAs(UnmanagedType.LPWStr)] string path);

    // The logger we should forward native messages to. This is referenced by nativeLog() which in turn for.
    private static IDiagnosticLogger? _logger;
    private static bool _isWindows = System.OperatingSystem.IsWindows();
    private static bool _isArm64 = RuntimeInformation.OSArchitecture == Architecture.Arm64;

    // This method is called from the C library and forwards incoming messages to the currently set _logger.
    // [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]  //  error CS3016: Arrays as attribute arguments is not CLS-complian
    [UnmanagedCallersOnly]
    private static void nativeLog(int cLevel, IntPtr format, IntPtr args, IntPtr userData)
    {
        try
        {
            nativeLogImpl(cLevel, format, args, userData);
        }
        catch
        {
            // never allow an exception back to native code - it would crash the app
        }
    }

    private static void nativeLogImpl(int cLevel, IntPtr format, IntPtr args, IntPtr userData)
    {
        var logger = _logger;
        if (logger is null || format == IntPtr.Zero || args == IntPtr.Zero)
        {
            return;
        }

        // see sentry.h: sentry_level_e
        var level = cLevel switch
        {
            -1 => SentryLevel.Debug,
            0 => SentryLevel.Info,
            1 => SentryLevel.Warning,
            2 => SentryLevel.Error,
            3 => SentryLevel.Fatal,
            _ => SentryLevel.Info,
        };

        if (!logger.IsEnabled(level))
        {
            return;
        }

        string? message = null;
        try
        {
            // We cannot access C var-arg (va_list) in c# thus we pass it back to vsnprintf to do the formatting.
            if (_isWindows)
            {
                var formattedLength = 1 + vsnprintf_windows(IntPtr.Zero, UIntPtr.Zero, format, args);
                WithAllocatedPtr(formattedLength, buffer =>
                {
                    vsnprintf_windows(buffer, (UIntPtr)formattedLength, format, args);
                    message = Marshal.PtrToStringAnsi(buffer);
                });
            }
            // For Linux/macOS, we must make a copy of the VaList to be able to pass it back...
            else if (_isArm64)
            {
                message = FormatWithVaList<VaListArm64>(format, args);
            }
            else
            {
                message = FormatWithVaList<VaListX64>(format, args);
            }
        }
        catch (Exception err)
        {
            logger.LogError(err, "Exception in native log forwarder.");
        }

        // If previous failed, try to at least print the unreplaced message pattern
        message ??= Marshal.PtrToStringAnsi(format);

        if (message != null)
        {
            logger.Log(level, $"[native] {message}");
        }
    }

    [DllImport("msvcrt", EntryPoint = "vsnprintf")]
    private static extern int vsnprintf_windows(IntPtr buffer, UIntPtr bufferSize, IntPtr format, IntPtr args);

    [DllImport("libc", EntryPoint = "vsnprintf")]
    private static extern int vsnprintf_linux(IntPtr buffer, UIntPtr bufferSize, IntPtr format, IntPtr args);

    // https://stackoverflow.com/a/4958507/2386130
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct VaListX64
    {
        private uint _gp_offset;
        private uint _fp_offset;
        private IntPtr _overflow_arg_area;
        private IntPtr _reg_save_area;
    }

    // https://github.com/ARM-software/abi-aa/blob/main/aapcs64/aapcs64.rst#definition-of-va-list
    [StructLayout(LayoutKind.Sequential)]
    private struct VaListArm64
    {
        private IntPtr __stack;
        private IntPtr __gr_top;
        private IntPtr __vr_top;
        private int __gr_offs;
        private int __vr_offs;
    }

    private static void WithAllocatedPtr(int size, Action<IntPtr> action)
    {
        var ptr = IntPtr.Zero;
        try
        {
            ptr = Marshal.AllocHGlobal(size);
            action(ptr);
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    private static void WithMarshalledStruct<T>(T structure, Action<IntPtr> action) where T : notnull =>
        WithAllocatedPtr(Marshal.SizeOf(structure), ptr =>
        {
            Marshal.StructureToPtr(structure, ptr, false);
            action(ptr);
        });

    private static string? FormatWithVaList<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.NonPublicConstructors)] T>(IntPtr format, IntPtr args) where T : struct
    {
        string? message = null;
        var argsStruct = Marshal.PtrToStructure<T>(args);
        var formattedLength = 0;
        WithMarshalledStruct(argsStruct, argsPtr =>
            formattedLength = 1 + vsnprintf_linux(IntPtr.Zero, UIntPtr.Zero, format, argsPtr)
        );

        WithAllocatedPtr(formattedLength, buffer =>
        WithMarshalledStruct(argsStruct, argsPtr =>
        {
            vsnprintf_linux(buffer, (UIntPtr)formattedLength, format, argsPtr);
            message = Marshal.PtrToStringAnsi(buffer);
        }));

        return message;
    }
}
