#nullable enable
// ReSharper disable once CheckNamespace
// Stack trace filters out Sentry frames by namespace

namespace Other.Tests.Internals;

public partial class DebugStackTraceTests
{
    private class Fixture
    {
        public SentryOptions SentryOptions { get; set; } = new();
        public InjectableDebugStackTrace GetSut() => new(SentryOptions);
    }

    private readonly Fixture _fixture = new();
    private static readonly string ThisNamespace = typeof(SentryStackTraceFactoryTests).Namespace!;

    // TODO: Create integration test to test this behaviour when publishing AOT apps
    // See https://github.com/getsentry/sentry-dotnet/issues/2772
    [Fact]
    public void CreateSentryStackFrame_AppNamespace_InAppFrame()
    {
        var frame = new StackFrame();
        var sut = _fixture.GetSut();

        var actual = sut.CreateFrame(new RealStackFrame(frame));

        Assert.True(actual?.InApp);
    }

    // TODO: Create integration test to test this behaviour when publishing AOT apps
    // See https://github.com/getsentry/sentry-dotnet/issues/2772
    [Fact]
    public void CreateSentryStackFrame_AppNamespaceExcluded_NotInAppFrame()
    {
        _fixture.SentryOptions.AddInAppExclude(ThisNamespace);
        var sut = _fixture.GetSut();
        var frame = new StackFrame();

        var actual = sut.CreateFrame(new RealStackFrame(frame));

        Assert.False(actual?.InApp);
    }

    // TODO: Create integration test to test this behaviour when publishing AOT apps
    // See https://github.com/getsentry/sentry-dotnet/issues/2772
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CreateSentryStackFrame_SystemType_NotInAppFrame(bool useEnhancedStackTrace)
    {
        // Arrange
        var sut = _fixture.GetSut();
        var exception = Assert.ThrowsAny<Exception>(() => _ = Convert.FromBase64String("This will throw."));
        var stackTrace = new StackTrace(exception);
        var frame = useEnhancedStackTrace ? EnhancedStackTrace.GetFrames(stackTrace)[0] : stackTrace.GetFrame(0);

        // Sanity Check: the top frame must belong to a BCL type, but which one depends on
        // how the runtime implements Convert.FromBase64String. .NET 10 surfaces
        // System.Convert; .NET 11 surfaces System.Buffers.Text.Base64. What this test
        // actually asserts - that a BCL frame is not in-app - is keyed off the namespace,
        // so check that rather than one specific type.
        Assert.NotNull(frame);
        var declaringType = frame.GetMethod()?.DeclaringType;
        Assert.NotNull(declaringType);
        Assert.StartsWith("System.", declaringType.FullName);

        // Act
        var actual = sut.CreateFrame(new RealStackFrame(frame));

        // Assert
        Assert.False(actual?.InApp);
    }

    // TODO: Create integration test to test this behaviour when publishing AOT apps
    // See https://github.com/getsentry/sentry-dotnet/issues/2772
    [Fact]
    public void CreateSentryStackFrame_NamespaceIncludedAndExcluded_IncludesTakesPrecedence()
    {
        _fixture.SentryOptions.AddInAppExclude(ThisNamespace);
        _fixture.SentryOptions.AddInAppInclude(ThisNamespace);
        var sut = _fixture.GetSut();
        var frame = new StackFrame();

        var actual = sut.CreateFrame(new RealStackFrame(frame));

        Assert.True(actual?.InApp);
    }

    // https://github.com/getsentry/sentry-dotnet/issues/64
    [Fact]
    public void DemangleAnonymousFunction_NullFunction_ContinuesNull()
    {
        var stackFrame = new SentryStackFrame
        {
            Function = null
        };

        DebugStackTrace.DemangleAnonymousFunction(stackFrame);
        Assert.Null(stackFrame.Function);
    }

    [Fact]
    public void DemangleAsyncFunctionName_NullModule_ContinuesNull()
    {
        var stackFrame = new SentryStackFrame
        {
            Module = null
        };

        DebugStackTrace.DemangleAnonymousFunction(stackFrame);
        Assert.Null(stackFrame.Module);
    }

    [Theory]
    [InlineData("<Unknown>", "Foo.dll")]
    [InlineData("/data/app/Foo.dll", "/data/app/Foo.dll")]
    public void GetManagedModuleDebugImage_AssemblyReader_ReadsByLocationOrScopeName(string fullyQualifiedName, string expectedName)
    {
        string? requestedName = null;
        _fixture.SentryOptions.AssemblyReader = name =>
        {
            requestedName = name;
            return null;
        };

        DebugStackTrace.GetManagedModuleDebugImage(new StubModule(fullyQualifiedName, "Foo.dll"), _fixture.SentryOptions);

        requestedName.Should().Be(expectedName);
    }

    [Fact]
    public void GetManagedModuleDebugImage_NoLocationAndNoAssemblyReader_DoesNotReadFromDisk()
    {
        var fileSystem = Substitute.For<IFileSystem>();
        fileSystem.FileExists(Arg.Any<string>()).Returns(true);
        _fixture.SentryOptions.FileSystem = fileSystem;

        var debugImage = DebugStackTrace.GetManagedModuleDebugImage(new StubModule("<Unknown>", "Foo.dll"), _fixture.SentryOptions);

        debugImage.Should().BeNull();
        fileSystem.DidNotReceiveWithAnyArgs().FileExists(default!);
    }

    [Fact]
    public void MergeDebugImages_Empty()
    {
        var sut = _fixture.GetSut();
        var e = new SentryEvent();
        sut.MergeDebugImagesInto(e);
        Assert.Null(e.DebugImages);
    }

    [Fact]
    public void MergeDebugImages_MultipleCalls_LogsWarning()
    {
        var logger = Substitute.For<IDiagnosticLogger>();
        logger.IsEnabled(Arg.Any<SentryLevel>()).Returns(true);
        _fixture.SentryOptions.DiagnosticLogger = logger;
        _fixture.SentryOptions.Debug = true;
        var sut = _fixture.GetSut();
        sut.Inject(1);

        var e = new SentryEvent();
        sut.MergeDebugImagesInto(e);
        Assert.NotNull(e.DebugImages);

        // Second call should log a warning
        sut.MergeDebugImagesInto(e);

        logger.Received(1).Log(
            SentryLevel.Warning,
            "Cannot call MergeDebugImagesInto multiple times. Event: '{0}'",
            null,
            Arg.Any<SentryId>()
            );
    }

    [Fact]
    public void MergeDebugImages()
    {
        var sut1 = _fixture.GetSut();
        sut1.Inject(1111);
        sut1.Inject(2222);
        sut1.Frames.Add(new SentryStackFrame() { Function = "1", AddressMode = "rel:0" });
        sut1.Frames.Add(new SentryStackFrame() { Function = "2", AddressMode = "rel:1" });
        sut1.Frames.Add(new SentryStackFrame() { Function = "3", AddressMode = "rel:0" });

        var e = new SentryEvent();
        sut1.MergeDebugImagesInto(e);
        Assert.NotNull(e.DebugImages);
        Assert.Equal(2, e.DebugImages.Count);
        Assert.Equal("1111.dll", e.DebugImages[0].CodeFile);
        Assert.Equal("2222.dll", e.DebugImages[1].CodeFile);

        // Stack trace isn't changed - there were no DebugImage relocations yet.
        CheckStackTraceIsUnchanged(sut1);

        var sut2 = _fixture.GetSut();
        sut2.Inject(3333);
        sut2.Inject(1111);
        sut2.Inject(4444);
        sut2.Frames.Add(new SentryStackFrame() { Function = "1", AddressMode = "rel:0" });
        sut2.Frames.Add(new SentryStackFrame() { Function = "2", AddressMode = "rel:1" });
        sut2.Frames.Add(new SentryStackFrame() { Function = "3", AddressMode = "rel:0" });
        sut2.Frames.Add(new SentryStackFrame() { Function = "4", AddressMode = "rel:2" });

        // Only the two new debug images are added.
        sut2.MergeDebugImagesInto(e);
        Assert.Equal(4, e.DebugImages.Count);
        Assert.Equal("1111.dll", e.DebugImages[0].CodeFile);
        Assert.Equal("2222.dll", e.DebugImages[1].CodeFile);
        Assert.Equal("3333.dll", e.DebugImages[2].CodeFile);
        Assert.Equal("4444.dll", e.DebugImages[3].CodeFile);

        // First stack trace must remain unchanged.
        CheckStackTraceIsUnchanged(sut1);

        // Stack trace is updated to reflect new positions
        Assert.Equal(4, sut2.Frames.Count);
        Assert.Equal("1", sut2.Frames[0].Function);
        Assert.Equal("rel:2", sut2.Frames[0].AddressMode);
        Assert.Equal("2", sut2.Frames[1].Function);
        Assert.Equal("rel:0", sut2.Frames[1].AddressMode);
        Assert.Equal("3", sut2.Frames[2].Function);
        Assert.Equal("rel:2", sut2.Frames[2].AddressMode);
        Assert.Equal("4", sut2.Frames[3].Function);
        Assert.Equal("rel:3", sut2.Frames[3].AddressMode);

        void CheckStackTraceIsUnchanged(SentryStackTrace stackTrace)
        {
            Assert.Equal(3, stackTrace.Frames.Count);
            Assert.Equal("1", stackTrace.Frames[0].Function);
            Assert.Equal("rel:0", stackTrace.Frames[0].AddressMode);
            Assert.Equal("2", stackTrace.Frames[1].Function);
            Assert.Equal("rel:1", stackTrace.Frames[1].AddressMode);
            Assert.Equal("3", stackTrace.Frames[2].Function);
            Assert.Equal("rel:0", stackTrace.Frames[2].AddressMode);
        }
    }

#if NET8_0_OR_GREATER
    [Fact]
    public void ParseNativeAOTToString()
    {
        var frame = DebugStackTrace.ParseNativeAOTToString(
            "System.Runtime.CompilerServices.TaskAwaiter.HandleNonSuccessAndDebuggerNotification(Task) + 0x42 at offset 66 in file:line:column <filename unknown>:0:0");
        Assert.Equal("System.Runtime.CompilerServices.TaskAwaiter", frame.Module);
        Assert.Equal("HandleNonSuccessAndDebuggerNotification(Task)", frame.Function);
        Assert.Null(frame.Package);

        frame = DebugStackTrace.ParseNativeAOTToString(
            "Program.<<Main>$>d__0.MoveNext() + 0xdd at offset 221 in file:line:column <filename unknown>:0:0");
        Assert.Equal("Program.<<Main>$>d__0", frame.Module);
        Assert.Equal("MoveNext()", frame.Function);
        Assert.Null(frame.Package);

        frame = DebugStackTrace.ParseNativeAOTToString(
            "Sentry.Samples.Console.Basic!<BaseAddress>+0x4abb3b at offset 283 in file:line:column <filename unknown>:0:0");
        Assert.Null(frame.Module);
        Assert.Null(frame.Function);
        Assert.Null(frame.Package);
    }

    [Fact]
    public void CreateFrame_NoMethodAndNoNativeImage_ReturnsNull()
    {
        var sut = _fixture.GetSut();

        var frame = sut.CreateFrame(new StubNativeAOTStackFrame { NativeImage = false });

        frame.Should().BeNull();
    }

    [Fact]
    public void CreateFrame_ForNativeAOT_AddsEachNativeDebugImageOnce()
    {
        var debugImage = new DebugImage { ImageAddress = 0x1000, CodeFile = "native.so" };
        var sut = _fixture.GetSut();
        sut.NativeDebugImages = new() { [0x1000] = debugImage };

        sut.CreateFrame(new StubNativeAOTStackFrame { ImageBase = 0x1000, IP = 0x1010 });
        sut.CreateFrame(new StubNativeAOTStackFrame { ImageBase = 0x1000, IP = 0x1020 });
        var evt = new SentryEvent();
        sut.MergeDebugImagesInto(evt);

        evt.DebugImages.Should().ContainSingle().Which.Should().BeSameAs(debugImage);
    }

#if NET9_0_OR_GREATER
    [Fact]
    public void CreateFrame_ForNativeAOT_UsesDiagnosticMethodInfo()
    {
        var sut = _fixture.GetSut();
        var frame = sut.CreateFrame(new StubNativeAOTStackFrame
        {
            RawToString = "SampleNativeAotMethod at offset 44 in file:line:column <filename unknown>:0:0",
            DiagnosticMethodInfo = DiagnosticMethodInfo.Create(SampleNativeAotMethod),
            FileName = "DebugStackTraceTests.cs",
            LineNumber = 42,
            ImageBase = 0x1000,
            IP = 0x102c,
        });

        Assert.NotNull(frame);
        Assert.Equal(typeof(DebugStackTraceTests).FullName, frame.Module);
        Assert.Equal(nameof(SampleNativeAotMethod), frame.Function);
        Assert.Equal(typeof(DebugStackTraceTests).Assembly.FullName, frame.Package);
        Assert.Equal("DebugStackTraceTests.cs", frame.FileName);
        Assert.Equal(42, frame.LineNumber);
        Assert.True(frame.InApp);
    }

    [Fact]
    public async Task CreateFrame_ForNativeAOT_AsyncStateMachine_DemanglesFunctionAndModule()
    {
        var sut = _fixture.GetSut();
        var asyncMethodInfo = await CaptureAsyncDiagnosticMethodInfo();
        var frame = sut.CreateFrame(new StubNativeAOTStackFrame
        {
            RawToString = "MoveNext at offset 120 in file:line:column <filename unknown>:0:0",
            DiagnosticMethodInfo = asyncMethodInfo,
            ImageBase = 0x1000,
            IP = 0x1078,
        });

        Assert.NotNull(frame);
        Assert.Equal(typeof(DebugStackTraceTests).FullName, frame.Module);
        Assert.Equal(nameof(CaptureAsyncDiagnosticMethodInfo), frame.Function);
        Assert.Equal(typeof(DebugStackTraceTests).Assembly.FullName, frame.Package);
    }

    [Fact]
    public void CreateFrames_ForNativeAOT_SkipsLeadingSentryFrames()
    {
        var sut = _fixture.GetSut();
        IStackFrame[] inputFrames =
        [
            new StubNativeAOTStackFrame
            {
                RawToString = "Close at offset 16 in file:line:column <filename unknown>:0:0",
                DiagnosticMethodInfo = DiagnosticMethodInfo.Create(SentrySdk.Close),
                ImageBase = 0x1000,
                IP = 0x1010,
            },
            new StubNativeAOTStackFrame
            {
                RawToString = "SampleNativeAotMethod at offset 32 in file:line:column <filename unknown>:0:0",
                DiagnosticMethodInfo = DiagnosticMethodInfo.Create(SampleNativeAotMethod),
                ImageBase = 0x2000,
                IP = 0x2020,
            }
        ];

        var result = sut.CreateFrames(inputFrames, isCurrentStackTrace: true, info => info?.StartsWith("Sentry", StringComparison.Ordinal) is true).ToList();

        var single = Assert.Single(result);
        Assert.Equal(typeof(DebugStackTraceTests).FullName, single.Module);
        Assert.Equal(nameof(SampleNativeAotMethod), single.Function);
    }

    [Fact]
    public void RealStackFrame_GetDiagnosticMethodInfo_ReturnsCurrentMethodMetadata()
    {
        var realFrame = new RealStackFrame(new StackFrame());

        var info = realFrame.GetDiagnosticMethodInfo();

        Assert.NotNull(info);
        Assert.Equal(nameof(RealStackFrame_GetDiagnosticMethodInfo_ReturnsCurrentMethodMetadata), info.Name);
        Assert.Contains(nameof(DebugStackTraceTests), info.DeclaringTypeName);
    }

    private static void SampleNativeAotMethod()
    {
    }

    private static async Task<DiagnosticMethodInfo?> CaptureAsyncDiagnosticMethodInfo()
    {
        await Task.Yield();
        return DiagnosticMethodInfo.Create(new StackFrame());
    }
#endif

#if ANDROID
    [Fact]
    public void CreateFrame_ForNativeAOT_LoadedNativeImage_AddsDebugImage()
    {
        IO.Sentry.Ndk.SentryNdk.LoadNativeLibraries();
        var image = Sentry.Android.NativeDebugImages.Load(_fixture.SentryOptions.DiagnosticLogger).Values
            .First(i => !string.IsNullOrEmpty(i.CodeId));
        var imageBase = (nint)image.ImageAddress!.Value;
        var sut = _fixture.GetSut();

        var frame = sut.CreateFrame(new StubNativeAOTStackFrame()
        {
            Function = "DoSomething(int, long)",
            Module = "Foo.Bar",
            ImageBase = imageBase,
            IP = imageBase + 1,
        });
        var evt = new SentryEvent();
        sut.MergeDebugImagesInto(evt);

        Assert.Equal(image.ImageAddress, frame?.ImageAddress);
        var debugImage = Assert.Single(evt.DebugImages!);
        Assert.Equal("elf", debugImage.Type);
        Assert.Equal(image.ImageAddress, debugImage.ImageAddress);
        Assert.False(string.IsNullOrEmpty(debugImage.DebugId));
        Assert.False(string.IsNullOrEmpty(debugImage.CodeFile));
    }

    [Fact]
    public void CreateFrame_ForNativeAOT_NdkDisabled_AddsNoDebugImage()
    {
        IO.Sentry.Ndk.SentryNdk.LoadNativeLibraries();
        var image = Sentry.Android.NativeDebugImages.Load(_fixture.SentryOptions.DiagnosticLogger).Values.First();
        var imageBase = (nint)image.ImageAddress!.Value;
        _fixture.SentryOptions.Native.EnableNdk = false;
        var sut = _fixture.GetSut();

        sut.CreateFrame(new StubNativeAOTStackFrame() { ImageBase = imageBase, IP = imageBase + 1 });
        var evt = new SentryEvent();
        sut.MergeDebugImagesInto(evt);

        Assert.Null(evt.DebugImages);
    }
#endif
#endif

    private class InjectableDebugStackTrace : DebugStackTrace
    {
        public InjectableDebugStackTrace(SentryOptions options) : base(options) { }

        public void Inject(int identifier)
        {
            DebugImages.Add(new DebugImage
            {
                CodeFile = $"{identifier}.dll",
                ModuleVersionId = new Guid($"00000000-0000-0000-0000-{identifier:D12}")
            });
        }
    }
    private class StubModule(string fullyQualifiedName, string scopeName) : Module
    {
        public override string FullyQualifiedName => fullyQualifiedName;
        public override string Name => fullyQualifiedName;
        public override string ScopeName => scopeName;
        public override Guid ModuleVersionId { get; } = Guid.NewGuid();
    }

    internal class StubNativeAOTStackFrame : IStackFrame
    {
        internal string? Function;
        internal string? Module;
        internal string? RawToString;
        internal string? FileName;
        internal int LineNumber;
        internal nint ImageBase;
        internal nint IP;
        internal bool NativeImage = true;
#if NET9_0_OR_GREATER
        internal DiagnosticMethodInfo? DiagnosticMethodInfo;
#endif

        public StackFrame? Frame => null;

        public int GetFileColumnNumber() => 0;

        public int GetFileLineNumber() => LineNumber;

        public string? GetFileName() => FileName;

        public int GetILOffset() => StackFrame.OFFSET_UNKNOWN;

        public MethodBase? GetMethod() => null;

#if NET9_0_OR_GREATER
        public DiagnosticMethodInfo? GetDiagnosticMethodInfo() => DiagnosticMethodInfo;
#endif

        public nint GetNativeImageBase() => ImageBase;

        public nint GetNativeIP() => IP;

        public bool HasNativeImage() => NativeImage;

        public override string ToString()
        {
            if (RawToString is not null)
            {
                return RawToString;
            }
            if (Function is not null && Module is not null)
            {
                return $"{Module}.{Function} + 0x{ImageBase:x} at offset 0x{IP - ImageBase:x} in file:line:column <filename unknown>:0:0";
            }
            else
            {
                return "<unknown>";
            }
        }
    }
}
