namespace Sentry.Tests.Internals.Extensions;

public class ClientReportExtensionsTests
{
    [Fact]
    public void EnvelopeContainsTransaction_ReportsDroppedSpans()
    {
        // Arrange
        var recorder = Substitute.For<IClientReportRecorder>();
        var hub = Substitute.For<IHub>();
        var tracer = new TransactionTracer(hub, "name", "op");
        var span1 = (SpanTracer)tracer.StartChild(null, tracer.SpanId, "span1");
        tracer.StartChild(null, span1.SpanId, "span2");
        tracer.StartChild(null, tracer.SpanId, "span3");
        var transaction = new SentryTransaction(tracer);
        var envelope = Envelope.FromTransaction(transaction);

        // Act
        recorder.RecordDiscardedEvents(DiscardReason.EventProcessor, envelope);

        // Assert
        recorder.Received(1).RecordDiscardedEvent(DiscardReason.EventProcessor, DataCategory.Transaction, 1);
        // 1 for each span + 1 for the transaction root span
        recorder.Received(1).RecordDiscardedEvent(DiscardReason.EventProcessor, DataCategory.Span, transaction.Spans.Count + 1);
    }

    [Fact]
    public void EnvelopeContainsLogs_ReportsEachLogAndBytes()
    {
        // Arrange
        var recorder = Substitute.For<IClientReportRecorder>();
        recorder.IsEnabled.Returns(true);
        var logs = new StructuredLog([CreateLog("first"), CreateLog("second"), CreateLog("third")]);
        var envelope = Envelope.FromLog(logs);

        // Act
        recorder.RecordDiscardedEvents(DiscardReason.QueueOverflow, envelope);

        // Assert
        recorder.Received(1).RecordDiscardedEvent(DiscardReason.QueueOverflow, DataCategory.LogItem, 3);
        recorder.Received(1).RecordDiscardedEvent(DiscardReason.QueueOverflow, DataCategory.LogByte, GetSerializedSize(logs));
    }

    [Fact]
    public void EnvelopeContainsMetrics_ReportsEachMetricAndBytes()
    {
        // Arrange
        var recorder = Substitute.For<IClientReportRecorder>();
        recorder.IsEnabled.Returns(true);
        var metrics = new TraceMetric([CreateMetric(1), CreateMetric(2)]);
        var envelope = Envelope.FromMetric(metrics);

        // Act
        recorder.RecordDiscardedEvents(DiscardReason.SendError, envelope);

        // Assert
        recorder.Received(1).RecordDiscardedEvent(DiscardReason.SendError, DataCategory.TraceMetric, 2);
        recorder.Received(1).RecordDiscardedEvent(DiscardReason.SendError, DataCategory.TraceMetricByte, GetSerializedSize(metrics));
    }

    [Fact]
    public async Task DeserializedEnvelopeContainsLogs_ReportsItemCountAndPayloadLength()
    {
        // Arrange
        var recorder = Substitute.For<IClientReportRecorder>();
        recorder.IsEnabled.Returns(true);
        var logs = new StructuredLog([CreateLog("first"), CreateLog("second")]);
        using var stream = new MemoryStream();
        await Envelope.FromLog(logs).SerializeAsync(stream, null);
        stream.Seek(0, SeekOrigin.Begin);
        using var envelope = await Envelope.DeserializeAsync(stream);

        // Act
        recorder.RecordDiscardedEvents(DiscardReason.CacheOverflow, envelope);

        // Assert
        recorder.Received(1).RecordDiscardedEvent(DiscardReason.CacheOverflow, DataCategory.LogItem, 2);
        recorder.Received(1).RecordDiscardedEvent(DiscardReason.CacheOverflow, DataCategory.LogByte, GetSerializedSize(logs));
    }

    [Fact]
    public void LogItemWithoutItemCount_ReportsOneLogAndPayloadLength()
    {
        // Arrange
        var recorder = Substitute.For<IClientReportRecorder>();
        recorder.IsEnabled.Returns(true);
        var header = new Dictionary<string, object> { ["type"] = EnvelopeItem.TypeValueLog };
        using var item = new EnvelopeItem(header, new StreamSerializable(new MemoryStream(new byte[42])));

        // Act
        recorder.RecordDiscardedEnvelopeItem(DiscardReason.RateLimitBackoff, item);

        // Assert
        recorder.Received(1).RecordDiscardedEvent(DiscardReason.RateLimitBackoff, DataCategory.LogItem, 1);
        recorder.Received(1).RecordDiscardedEvent(DiscardReason.RateLimitBackoff, DataCategory.LogByte, 42);
    }

    [Fact]
    public void RecordDiscardedMetric_ReportsMetricAndBytes()
    {
        // Arrange
        var recorder = Substitute.For<IClientReportRecorder>();
        recorder.IsEnabled.Returns(true);

        // Act
        recorder.RecordDiscardedMetric(DiscardReason.Backpressure, CreateMetric(1));

        // Assert
        recorder.Received(1).RecordDiscardedEvent(DiscardReason.Backpressure, DataCategory.TraceMetric);
        recorder.Received(1).RecordDiscardedEvent(DiscardReason.Backpressure, DataCategory.TraceMetricByte, Arg.Is<int>(bytes => bytes > 0));
    }

    [Fact]
    public void RecordDiscardedLog_RecorderDisabled_DoesNotMeasureBytes()
    {
        // Arrange
        var recorder = Substitute.For<IClientReportRecorder>();
        recorder.IsEnabled.Returns(false);
        var attribute = new CountingToString();
        var log = CreateLog("message");
        log.SetAttribute("counted", attribute);

        // Act
        recorder.RecordDiscardedLog(DiscardReason.BeforeSend, log);

        // Assert
        attribute.Calls.Should().Be(0);
        recorder.DidNotReceive().RecordDiscardedEvent(DiscardReason.BeforeSend, DataCategory.LogByte, Arg.Any<int>());
    }

    [Fact]
    public void RecordDiscardedLog_SerializationThrows_ReportsLogWithoutBytes()
    {
        // Arrange
        var recorder = Substitute.For<IClientReportRecorder>();
        recorder.IsEnabled.Returns(true);
        var log = CreateLog("message");
        log.SetAttribute("throws", new ThrowingToString());

        // Act
        recorder.RecordDiscardedLog(DiscardReason.BeforeSend, log);

        // Assert
        recorder.Received(1).RecordDiscardedEvent(DiscardReason.BeforeSend, DataCategory.LogItem);
        recorder.DidNotReceive().RecordDiscardedEvent(DiscardReason.BeforeSend, DataCategory.LogByte, Arg.Any<int>());
    }

    private static SentryLog CreateLog(string message) =>
        new(DateTimeOffset.MinValue, SentryId.Empty, SentryLogLevel.Info, message);

    private static SentryMetric<int> CreateMetric(int value) =>
        new(DateTimeOffset.MinValue, SentryId.Empty, SentryMetricType.Counter, "counter", value);

    private static int GetSerializedSize(ISentryJsonSerializable payload)
    {
        using var stream = new MemoryStream();
        new JsonSerializable(payload).Serialize(stream, null);
        return (int)stream.Length;
    }

    private sealed class CountingToString
    {
        public int Calls { get; private set; }

        public override string ToString()
        {
            Calls++;
            return "counted";
        }
    }

    private sealed class ThrowingToString
    {
        public override string ToString() => throw new InvalidOperationException();
    }
}
