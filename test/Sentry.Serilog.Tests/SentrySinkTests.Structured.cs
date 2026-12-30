#nullable enable
using Serilog.Formatting;

namespace Sentry.Serilog.Tests;

public partial class SentrySinkTests
{
    [Fact]
    public void Emit_StructuredLogging_CapturesLog()
    {
        InMemorySentryStructuredLogger capturer = new();
        _fixture.Hub.Logger.Returns(capturer);

        var sut = _fixture.GetSut();
        var logger = new LoggerConfiguration().WriteTo.Sink(sut).MinimumLevel.Verbose().CreateLogger();

        logger.Write(LogEventLevel.Information, "Message");

        capturer.Logs.Should().HaveCount(1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Emit_StructuredLogging_RequiresHubOptions(bool isEnabled)
    {
        InMemorySentryStructuredLogger capturer = new();
        _fixture.Hub.Logger.Returns(capturer);

        if (!isEnabled)
        {
            SentryClientExtensions.SentryOptionsForTestingOnly = null;
        }

        var sut = _fixture.GetSut();
        var logger = new LoggerConfiguration().WriteTo.Sink(sut).MinimumLevel.Verbose().CreateLogger();

        logger.Write(LogEventLevel.Information, "Message");

        capturer.Logs.Should().HaveCount(isEnabled ? 1 : 0);
    }

    [Theory]
    [InlineData(LogEventLevel.Verbose, SentryLogLevel.Trace)]
    [InlineData(LogEventLevel.Debug, SentryLogLevel.Debug)]
    [InlineData(LogEventLevel.Information, SentryLogLevel.Info)]
    [InlineData(LogEventLevel.Warning, SentryLogLevel.Warning)]
    [InlineData(LogEventLevel.Error, SentryLogLevel.Error)]
    [InlineData(LogEventLevel.Fatal, SentryLogLevel.Fatal)]
    public void Emit_StructuredLogging_LogLevel(LogEventLevel level, SentryLogLevel expected)
    {
        InMemorySentryStructuredLogger capturer = new();
        _fixture.Hub.Logger.Returns(capturer);

        var sut = _fixture.GetSut();
        var logger = new LoggerConfiguration().WriteTo.Sink(sut).MinimumLevel.Verbose().CreateLogger();

        logger.Write(level, "Message");

        capturer.Logs.Should().ContainSingle().Which.Level.Should().Be(expected);
    }

    [Theory]
    [InlineData(null, 6)]
    [InlineData(LogEventLevel.Warning, 3)]
    [InlineData(LogEventLevel.Fatal + 1, 0)]
    public void Emit_MinimumLogLevel_FiltersOnlyLogs(LogEventLevel? minimumLogLevel, int expectedLogs)
    {
        InMemorySentryStructuredLogger capturer = new();
        _fixture.Hub.Logger.Returns(capturer);
        if (minimumLogLevel is { } level)
        {
            _fixture.Options.MinimumLogLevel = level;
        }

        var sut = _fixture.GetSut();
        var logger = new LoggerConfiguration().WriteTo.Sink(sut).MinimumLevel.Verbose().CreateLogger();

        for (var written = LogEventLevel.Verbose; written <= LogEventLevel.Fatal; written++)
        {
            logger.Write(written, "Message");
        }

        capturer.Logs.Should().HaveCount(expectedLogs);
        _fixture.Scope.Breadcrumbs.Should().HaveCount(4);
        _fixture.Hub.Received(2).CaptureEvent(Arg.Any<SentryEvent>());
    }

    [Theory]
    [InlineData(LogEventLevel.Error, 0)]
    [InlineData(LogEventLevel.Warning, 1)]
    public void Emit_BelowBreadcrumbAndLogLevels_FormatsOnlyForEvents(LogEventLevel minimumEventLevel, int expected)
    {
        var formatter = Substitute.For<ITextFormatter>();
        _fixture.Options.TextFormatter = formatter;
        _fixture.Options.MinimumEventLevel = minimumEventLevel;
        _fixture.Options.MinimumBreadcrumbLevel = LogEventLevel.Error;
        _fixture.Options.MinimumLogLevel = LogEventLevel.Error;
        var logger = new LoggerConfiguration().WriteTo.Sink(_fixture.GetSut()).CreateLogger();

        logger.Warning("Message");

        formatter.Received(expected).Format(Arg.Any<LogEvent>(), Arg.Any<TextWriter>());
        _fixture.Hub.Received(expected).CaptureEvent(Arg.Any<SentryEvent>());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Emit_StructuredLogging_LogEvent(bool withActiveSpan)
    {
        InMemorySentryStructuredLogger capturer = new();
        _fixture.Hub.Logger.Returns(capturer);
        _fixture.SentryOptions.Environment = "test-environment";
        _fixture.SentryOptions.Release = "test-release";

        if (withActiveSpan)
        {
            var span = Substitute.For<ISpan>();
            span.TraceId.Returns(SentryId.Create());
            span.SpanId.Returns(SpanId.Create());
            _fixture.Hub.GetSpan().Returns(span);
        }
        else
        {
            _fixture.Hub.GetSpan().Returns((ISpan?)null);
        }

        var sut = _fixture.GetSut();
        var logger = new LoggerConfiguration()
            .WriteTo.Sink(sut)
            .MinimumLevel.Verbose()
            .Enrich.WithProperty("Scalar-Property", 42)
            .Enrich.WithProperty("Sequence-Property", new[] { 41, 42, 43 })
            .Enrich.WithProperty("Dictionary-Property", new Dictionary<string, string> { { "key", "value" } })
            .Enrich.WithProperty("Structure-Property", (Number: 42, Text: "42"))
            .CreateLogger();

        logger.Write(LogEventLevel.Information,
            "Message with Scalar property {Scalar}, Sequence property: {Sequence}, Dictionary property: {Dictionary}, and Structure property: {Structure}.",
            42, new[] { 41, 42, 43 }, new Dictionary<string, string> { { "key", "value" } }, (Number: 42, Text: "42"));

        var log = capturer.Logs.Should().ContainSingle().Which;
        log.Timestamp.Should().BeOnOrBefore(DateTimeOffset.Now);
        log.TraceId.Should().Be(withActiveSpan ? _fixture.Hub.GetSpan()!.TraceId : _fixture.Scope.PropagationContext.TraceId);
        log.Level.Should().Be(SentryLogLevel.Info);
        log.Message.Should().Be("""Message with Scalar property 42, Sequence property: [41, 42, 43], Dictionary property: [("key": "value")], and Structure property: [42, "42"].""");
        log.Template.Should().Be("Message with Scalar property {Scalar}, Sequence property: {Sequence}, Dictionary property: {Dictionary}, and Structure property: {Structure}.");
        log.Parameters.Should().HaveCount(4);
        log.Parameters[0].Should().BeEquivalentTo(new KeyValuePair<string, int>("Scalar", 42));
        log.Parameters[1].Should().BeEquivalentTo(new KeyValuePair<string, string>("Sequence", "[41, 42, 43]"));
        log.Parameters[2].Should().BeEquivalentTo(new KeyValuePair<string, string>("Dictionary", """[("key": "value")]"""));
        log.Parameters[3].Should().BeEquivalentTo(new KeyValuePair<string, string>("Structure", """[42, "42"]"""));
        log.SpanId.Should().Be(withActiveSpan ? _fixture.Hub.GetSpan()!.SpanId : null);

        log.TryGetAttribute("sentry.environment", out object? environment).Should().BeTrue();
        environment.Should().Be("test-environment");
        log.TryGetAttribute("sentry.release", out object? release).Should().BeTrue();
        release.Should().Be("test-release");
        log.TryGetAttribute("sentry.origin", out object? origin).Should().BeTrue();
        origin.Should().Be("auto.log.serilog");
        log.TryGetAttribute("sentry.sdk.name", out object? sdkName).Should().BeTrue();
        sdkName.Should().Be(SdkVersion.Instance.Name);
        log.TryGetAttribute("sentry.sdk.version", out object? sdkVersion).Should().BeTrue();
        sdkVersion.Should().Be(SdkVersion.Instance.Version);

        log.TryGetAttribute("property.Scalar-Property", out object? scalar).Should().BeTrue();
        scalar.Should().Be(42);
        log.TryGetAttribute("property.Sequence-Property", out object? sequence).Should().BeTrue();
        sequence.Should().Be("[41, 42, 43]");
        log.TryGetAttribute("property.Dictionary-Property", out object? dictionary).Should().BeTrue();
        dictionary.Should().Be("""[("key": "value")]""");
        log.TryGetAttribute("property.Structure-Property", out object? structure).Should().BeTrue();
        structure.Should().Be("""[42, "42"]""");
    }

    [Fact]
    public void Emit_StructuredLoggingWithException_NoBreadcrumb()
    {
        InMemorySentryStructuredLogger capturer = new();
        _fixture.Hub.Logger.Returns(capturer);

        var sut = _fixture.GetSut();
        var logger = new LoggerConfiguration().WriteTo.Sink(sut).MinimumLevel.Verbose().CreateLogger();

        logger.Write(LogEventLevel.Error, new Exception("expected message"), "Message");

        _fixture.Scope.Breadcrumbs.Should().BeEmpty();
        capturer.Logs.Should().ContainSingle().Which.Message.Should().Be("Message");
    }

    [Fact]
    public void Emit_StructuredLoggingWithoutException_LeavesBreadcrumb()
    {
        InMemorySentryStructuredLogger capturer = new();
        _fixture.Hub.Logger.Returns(capturer);

        var sut = _fixture.GetSut();
        var logger = new LoggerConfiguration().WriteTo.Sink(sut).MinimumLevel.Verbose().CreateLogger();

        logger.Write(LogEventLevel.Error, (Exception?)null, "Message");

        _fixture.Scope.Breadcrumbs.Should().ContainSingle().Which.Message.Should().Be("Message");
        capturer.Logs.Should().ContainSingle().Which.Message.Should().Be("Message");
    }
}
