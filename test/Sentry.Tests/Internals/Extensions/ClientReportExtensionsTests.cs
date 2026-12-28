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
    public void RecordDiscardedEvents_BatchOfMetrics_ReportsEachMetric()
    {
        // Arrange
        var recorder = Substitute.For<IClientReportRecorder>();
        var envelope = Envelope.FromMetric(new TraceMetric([CreateMetric(1), CreateMetric(2)]));

        // Act
        recorder.RecordDiscardedEvents(DiscardReason.SendError, envelope);

        // Assert
        recorder.Received(1).RecordDiscardedEvent(DiscardReason.SendError, DataCategory.TraceMetric, 2);
    }

    [Fact]
    public void RecordDiscardedEvents_CorruptItemCount_ReportsOne()
    {
        // Arrange
        var recorder = Substitute.For<IClientReportRecorder>();
        var header = new Dictionary<string, object> { ["type"] = EnvelopeItem.TypeValueLog, ["item_count"] = "corrupt" };
        using var item = new EnvelopeItem(header, new StreamSerializable(Stream.Null));

        // Act
        recorder.RecordDiscardedEvents(DiscardReason.CacheOverflow, item);

        // Assert
        recorder.Received(1).RecordDiscardedEvent(DiscardReason.CacheOverflow, DataCategory.LogItem, 1);
    }

    private static SentryMetric<int> CreateMetric(int value) =>
        new(DateTimeOffset.MinValue, SentryId.Empty, SentryMetricType.Counter, "counter", value);
}
