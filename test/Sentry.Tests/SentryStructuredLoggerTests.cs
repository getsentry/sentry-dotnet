#nullable enable

namespace Sentry.Tests;

/// <summary>
/// <see href="https://develop.sentry.dev/sdk/telemetry/logs/"/>
/// </summary>
public partial class SentryStructuredLoggerTests : IDisposable
{
    internal sealed class Fixture
    {
        public Fixture()
        {
            DiagnosticLogger = new InMemoryDiagnosticLogger();
            Hub = Substitute.For<IHub>();
            ClientReportRecorder = Substitute.For<IClientReportRecorder>();
            Options = new SentryOptions
            {
                Debug = true,
                DiagnosticLogger = DiagnosticLogger,
                ClientReportRecorder = ClientReportRecorder,
            };
            Clock = new MockClock(new DateTimeOffset(2025, 04, 22, 14, 51, 00, 789, TimeSpan.FromHours(2)));
            BatchSize = 2;
            BatchTimeout = Timeout.InfiniteTimeSpan;
            TraceId = SentryId.Create();
            SpanId = Sentry.SpanId.Create();

            Hub.IsEnabled.Returns(true);

            var span = Substitute.For<ISpan>();
            span.TraceId.Returns(TraceId);
            span.SpanId.Returns(SpanId.Value);
            Hub.GetSpan().Returns(span);

            ExpectedAttributes = new Dictionary<string, string>(1)
            {
                { "attribute-key", "attribute-value" },
            };
        }

        public InMemoryDiagnosticLogger DiagnosticLogger { get; }
        public IHub Hub { get; }
        public IClientReportRecorder ClientReportRecorder { get; }
        public SentryOptions Options { get; }
        public ISystemClock Clock { get; }
        public int BatchSize { get; set; }
        public TimeSpan BatchTimeout { get; set; }
        public SentryId TraceId { get; private set; }
        public SpanId? SpanId { get; private set; }

        public Dictionary<string, string> ExpectedAttributes { get; }

        public void WithoutActiveSpan()
        {
            Hub.GetSpan().Returns((ISpan?)null);

            var scope = new Scope();
            Hub.SubstituteConfigureScope(scope);
            TraceId = scope.PropagationContext.TraceId;
            SpanId = null;
        }

        public SentryStructuredLogger GetSut() => SentryStructuredLogger.Create(Hub, Options, Clock, BatchSize, BatchTimeout);
    }

    private readonly Fixture _fixture;

    public SentryStructuredLoggerTests()
    {
        _fixture = new Fixture();
    }

    public void Dispose()
    {
        _fixture.DiagnosticLogger.Entries.Should().BeEmpty();
    }

    [Fact]
    public void Create_NewDefaultInstance()
    {
        var instance = _fixture.GetSut();
        var other = _fixture.GetSut();

        instance.Should().BeOfType<DefaultSentryStructuredLogger>();
        instance.Should().NotBeSameAs(other);
    }

    [Fact]
    public void Log_WithoutActiveSpan_CapturesEnvelope()
    {
        _fixture.WithoutActiveSpan();
        var logger = _fixture.GetSut();

        Envelope envelope = null!;
        _fixture.Hub.CaptureEnvelope(Arg.Do<Envelope>(arg => envelope = arg));

        logger.LogTrace(ConfigureLog, "Template string with arguments: {0}, {1}, {2}, {3}", "string", true, 1, 2.2);
        logger.Flush();

        _fixture.Hub.Received(1).CaptureEnvelope(Arg.Any<Envelope>());
        _fixture.AssertEnvelope(envelope, SentryLogLevel.Trace);
    }

    [Fact]
    public void Log_WithBeforeSendLog_InvokesCallback()
    {
        var invocations = 0;
        SentryLog configuredLog = null!;

        _fixture.Options.SetBeforeSendLog((SentryLog log) =>
        {
            invocations++;
            configuredLog = log;
            return log;
        });
        var logger = _fixture.GetSut();

        logger.LogTrace(ConfigureLog, "Template string with arguments: {0}, {1}, {2}, {3}", "string", true, 1, 2.2);
        logger.Flush();

        _fixture.Hub.Received(1).CaptureEnvelope(Arg.Any<Envelope>());
        invocations.Should().Be(1);
        _fixture.AssertLog(configuredLog, SentryLogLevel.Trace);
    }

    [Fact]
    public void Log_WhenBeforeSendLogReturnsNull_DoesNotCaptureEnvelope()
    {
        var invocations = 0;

        _fixture.Options.SetBeforeSendLog((SentryLog log) =>
        {
            invocations++;
            return null;
        });
        var logger = _fixture.GetSut();

        logger.LogTrace(ConfigureLog, "Template string with arguments: {0}, {1}, {2}, {3}", "string", true, 1, 2.2);

        _fixture.Hub.Received(0).CaptureEnvelope(Arg.Any<Envelope>());
        invocations.Should().Be(1);
        _fixture.ClientReportRecorder.Received(1).RecordDiscardedEvent(DiscardReason.BeforeSend, DataCategory.LogItem);
        var entry = _fixture.DiagnosticLogger.Dequeue();
        entry.Level.Should().Be(SentryLevel.Info);
        entry.Message.Should().Be("Log dropped by BeforeSendLog callback.");
        entry.Exception.Should().BeNull();
        entry.Args.Should().BeEmpty();
    }

    [Fact]
    public void Log_InvalidFormat_DoesNotCaptureEnvelope()
    {
        var logger = _fixture.GetSut();

        logger.LogTrace("Template string with arguments: {0}, {1}, {2}, {3}, {4}", "string", true, 1, 2.2);

        _fixture.Hub.Received(0).CaptureEnvelope(Arg.Any<Envelope>());
        var entry = _fixture.DiagnosticLogger.Dequeue();
        entry.Level.Should().Be(SentryLevel.Error);
        entry.Message.Should().Be("Template string does not match the provided argument. The Log will be dropped.");
        entry.Exception.Should().BeOfType<FormatException>();
        entry.Args.Should().BeEmpty();
        _fixture.ClientReportRecorder.Received(1).RecordDiscardedEvent(DiscardReason.Invalid, DataCategory.LogItem);
    }

    [Fact]
    public void Log_InvalidConfigureLog_DoesNotCaptureEnvelope()
    {
        var logger = _fixture.GetSut();

        logger.LogTrace(static (SentryLog log) => throw new InvalidOperationException(), "Template string with arguments: {0}, {1}, {2}, {3}", "string", true, 1, 2.2);

        _fixture.Hub.Received(0).CaptureEnvelope(Arg.Any<Envelope>());
        var entry = _fixture.DiagnosticLogger.Dequeue();
        entry.Level.Should().Be(SentryLevel.Error);
        entry.Message.Should().Be("The configureLog callback threw an exception. The Log will be dropped.");
        entry.Exception.Should().BeOfType<InvalidOperationException>();
        entry.Args.Should().BeEmpty();
        _fixture.ClientReportRecorder.Received(1).RecordDiscardedEvent(DiscardReason.CallbackError, DataCategory.LogItem);
    }

    [Fact]
    public void Log_InvalidBeforeSendLog_DoesNotCaptureEnvelope()
    {
        _fixture.Options.SetBeforeSendLog(static (SentryLog log) => throw new InvalidOperationException());
        var logger = _fixture.GetSut();

        logger.LogTrace("Template string with arguments: {0}, {1}, {2}, {3}", "string", true, 1, 2.2);

        _fixture.Hub.Received(0).CaptureEnvelope(Arg.Any<Envelope>());
        var entry = _fixture.DiagnosticLogger.Dequeue();
        entry.Level.Should().Be(SentryLevel.Error);
        entry.Message.Should().Be("The BeforeSendLog callback threw an exception. The Log will be dropped.");
        entry.Exception.Should().BeOfType<InvalidOperationException>();
        entry.Args.Should().BeEmpty();
        _fixture.ClientReportRecorder.Received(1).RecordDiscardedEvent(DiscardReason.CallbackError, DataCategory.LogItem);
    }

    [Fact]
    public void Flush_AfterLog_CapturesEnvelope()
    {
        var logger = _fixture.GetSut();

        Envelope envelope = null!;
        _fixture.Hub.CaptureEnvelope(Arg.Do<Envelope>(arg => envelope = arg));

        logger.Flush();
        _fixture.Hub.Received(0).CaptureEnvelope(Arg.Any<Envelope>());
        envelope.Should().BeNull();

        logger.LogTrace(ConfigureLog, "Template string with arguments: {0}, {1}, {2}, {3}", "string", true, 1, 2.2);
        _fixture.Hub.Received(0).CaptureEnvelope(Arg.Any<Envelope>());
        envelope.Should().BeNull();

        logger.Flush();
        _fixture.Hub.Received(1).CaptureEnvelope(Arg.Any<Envelope>());
        _fixture.AssertEnvelope(envelope, SentryLogLevel.Trace);
    }

    [Fact]
    public void Dispose_BeforeLog_DoesNotCaptureEnvelope()
    {
        var logger = _fixture.GetSut();

        var defaultLogger = logger.Should().BeOfType<DefaultSentryStructuredLogger>().Which;
        defaultLogger.Dispose();
        logger.LogTrace(ConfigureLog, "Template string with arguments: {0}, {1}, {2}, {3}", "string", true, 1, 2.2);

        _fixture.Hub.Received(0).CaptureEnvelope(Arg.Any<Envelope>());
        var entry = _fixture.DiagnosticLogger.Dequeue();
        entry.Level.Should().Be(SentryLevel.Info);
        entry.Message.Should().Be("{0}-Buffer full ... dropping {0}");
        entry.Exception.Should().BeNull();
        entry.Args.Should().BeEquivalentTo([nameof(SentryLog)]);
    }

    [Fact]
    public void Log_WithScopeUser_SetsUserAttributes()
    {
        var scope = new Scope();
        scope.User = new SentryUser { Id = "user-id", Username = "user-name", Email = "user@example.com" };
        _fixture.Hub.SubstituteConfigureScope(scope);

        SentryLog capturedLog = null!;
        _fixture.Options.SetBeforeSendLog((SentryLog log) =>
        {
            capturedLog = log;
            return log;
        });
        var logger = _fixture.GetSut();

        logger.LogInfo("A message");
        logger.Flush();

        capturedLog.Should().NotBeNull();
        capturedLog.Attributes.ShouldContain("user.id", "user-id");
        capturedLog.Attributes.ShouldContain("user.name", "user-name");
        capturedLog.Attributes.ShouldContain("user.email", "user@example.com");
    }

    [Fact]
    public void Log_WithoutScopeUser_DoesNotSetUserAttributes()
    {
        var scope = new Scope();
        _fixture.Hub.SubstituteConfigureScope(scope);

        SentryLog capturedLog = null!;
        _fixture.Options.SetBeforeSendLog((SentryLog log) =>
        {
            capturedLog = log;
            return log;
        });
        var logger = _fixture.GetSut();

        logger.LogInfo("A message");
        logger.Flush();

        capturedLog.Should().NotBeNull();
        capturedLog.Attributes.ShouldNotContain<object>("user.id");
        capturedLog.Attributes.ShouldNotContain<object>("user.name");
        capturedLog.Attributes.ShouldNotContain<object>("user.email");
    }

    [Fact]
    public void Log_ConfigureLogSetsDefaultAttribute_KeepsUserValue()
    {
        var scope = new Scope();
        scope.User = new SentryUser { Id = "scope-user-id" };
        _fixture.Hub.SubstituteConfigureScope(scope);
        _fixture.Options.Environment = "options-environment";
        _fixture.Options.ServerName = "options-server";

        SentryLog capturedLog = null!;
        _fixture.Options.SetBeforeSendLog((SentryLog log) =>
        {
            capturedLog = log;
            return log;
        });
        var logger = _fixture.GetSut();

        logger.LogInfo(static log =>
        {
            log.SetAttribute("sentry.environment", "custom-environment");
            log.SetAttribute("server.address", "custom-server");
            log.SetAttribute("user.id", "custom-user-id");
        }, "A message");
        logger.Flush();

        capturedLog.Should().NotBeNull();
        capturedLog.Attributes.ShouldContain("sentry.environment", "custom-environment");
        capturedLog.Attributes.ShouldContain("server.address", "custom-server");
        capturedLog.Attributes.ShouldContain("user.id", "custom-user-id");
    }

    private static void ConfigureLog(SentryLog log)
    {
        log.SetAttribute("attribute-key", "attribute-value");
    }
}

internal static class LoggerAssertionExtensions
{
    public static void AssertEnvelope(this SentryStructuredLoggerTests.Fixture fixture, Envelope envelope, SentryLogLevel level)
    {
        envelope.Header.Should().ContainSingle().Which.Key.Should().Be("sdk");
        var item = envelope.Items.Should().ContainSingle().Which;

        var log = item.Payload.Should().BeOfType<JsonSerializable>().Which.Source.Should().BeOfType<StructuredLog>().Which;
        AssertLog(fixture, log, level);

        Assert.Collection(item.Header,
            element => Assert.Equal(CreateHeader("type", "log"), element),
            element => Assert.Equal(CreateHeader("item_count", 1), element),
            element => Assert.Equal(CreateHeader("content_type", "application/vnd.sentry.items.log+json"), element));
    }

    public static void AssertEnvelopeWithoutAttributes(this SentryStructuredLoggerTests.Fixture fixture, Envelope envelope, SentryLogLevel level)
    {
        fixture.ExpectedAttributes.Clear();
        AssertEnvelope(fixture, envelope, level);
    }

    public static void AssertLog(this SentryStructuredLoggerTests.Fixture fixture, StructuredLog log, SentryLogLevel level)
    {
        var items = log.Items;
        items.Length.Should().Be(1);
        AssertLog(fixture, items[0], level);
    }

    public static void AssertLog(this SentryStructuredLoggerTests.Fixture fixture, SentryLog log, SentryLogLevel level)
    {
        log.Timestamp.Should().Be(fixture.Clock.GetUtcNow());
        log.TraceId.Should().Be(fixture.TraceId);
        log.Level.Should().Be(level);
        log.Message.Should().Be("Template string with arguments: string, True, 1, 2.2");
        log.Template.Should().Be("Template string with arguments: {0}, {1}, {2}, {3}");
        log.Parameters.Should().BeEquivalentTo(new KeyValuePair<string, object>[] { new("0", "string"), new("1", true), new("2", 1), new("3", 2.2), });
        log.SpanId.Should().Be(fixture.SpanId);

        foreach (var expectedAttribute in fixture.ExpectedAttributes)
        {
            log.Attributes.ShouldContain<string>(expectedAttribute.Key, expectedAttribute.Value);
        }
    }

    private static KeyValuePair<string, object?> CreateHeader(string name, object? value)
    {
        return new KeyValuePair<string, object?>(name, value);
    }

    public static SentryLog ShouldContainSingleLog(this Envelope envelope)
    {
        var envelopeItem = envelope.Items.Should().ContainSingle().Which;
        var serializable = envelopeItem.Payload.Should().BeOfType<JsonSerializable>().Which;
        var log = serializable.Source.Should().BeOfType<StructuredLog>().Which;

        log.Items.Length.Should().Be(1);
        return log.Items[0];
    }
}
