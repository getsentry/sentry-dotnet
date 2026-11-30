using Sentry.Extensibility;
using Sentry.Protocol;
using Sentry.Protocol.Envelopes;

namespace Sentry.Internal.Extensions;

internal static class ClientReportExtensions
{
    public static void RecordDiscardedEvents(this IClientReportRecorder recorder, DiscardReason reason, Envelope envelope)
    {
        foreach (var item in envelope.Items)
        {
            recorder.RecordDiscardedEnvelopeItem(reason, item);
        }
    }

    public static void RecordDiscardedEnvelopeItem(this IClientReportRecorder recorder, DiscardReason reason, EnvelopeItem item)
    {
        switch (item.Payload)
        {
            case JsonSerializable { Source: StructuredLog logs }:
                recorder.RecordDiscardedEvent(reason, DataCategory.LogItem, logs.Length);
                recorder.RecordDiscardedEvent(reason, DataCategory.LogByte, logs.GetSerializedSize());
                return;
            case JsonSerializable { Source: TraceMetric metrics }:
                recorder.RecordDiscardedEvent(reason, DataCategory.TraceMetric, metrics.Length);
                recorder.RecordDiscardedEvent(reason, DataCategory.TraceMetricByte, metrics.GetSerializedSize());
                return;
        }

        recorder.RecordDiscardedEvent(reason, item.DataCategory);
        if (item.DataCategory.Equals(DataCategory.Transaction))
        {
            if (item.Payload is JsonSerializable { Source: SentryTransaction transaction })
            {
                // Span count + 1 (transaction/root span)
                recorder.RecordDiscardedEvent(reason, DataCategory.Span, transaction.Spans.Count + 1);
            }
        }
    }

    public static void RecordDiscardedLog(this IClientReportRecorder recorder, DiscardReason reason, SentryLog log)
    {
        recorder.RecordDiscardedEvent(reason, DataCategory.LogItem);
        recorder.RecordDiscardedEvent(reason, DataCategory.LogByte, GetSerializedSize(log.WriteTo));
    }

    public static void RecordDiscardedMetric(this IClientReportRecorder recorder, DiscardReason reason, SentryMetric metric)
    {
        recorder.RecordDiscardedEvent(reason, DataCategory.TraceMetric);
        recorder.RecordDiscardedEvent(reason, DataCategory.TraceMetricByte, GetSerializedSize(metric.WriteTo));
    }

    private static int GetSerializedSize(this ISentryJsonSerializable serializable) => GetSerializedSize(serializable.WriteTo);

    private static int GetSerializedSize(Action<Utf8JsonWriter, IDiagnosticLogger?> write)
    {
        using var stream = new ByteCountingStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            write(writer, null);
        }

        return (int)stream.Length;
    }

    private sealed class ByteCountingStream : Stream
    {
        private long _length;

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => _length;

        public override long Position
        {
            get => _length;
            set => throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count) => _length += count;

#if NETCOREAPP2_1_OR_GREATER || NETSTANDARD2_1
        public override void Write(ReadOnlySpan<byte> buffer) => _length += buffer.Length;
#endif

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
