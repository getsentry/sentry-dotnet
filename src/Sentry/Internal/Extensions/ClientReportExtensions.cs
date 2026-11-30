using Sentry.Extensibility;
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
        if (item.ByteDataCategory is { } byteCategory)
        {
            recorder.RecordDiscardedEvent(reason, item.DataCategory, item.TryGetItemCount() ?? 1);
            recorder.RecordDiscardedBytes(reason, byteCategory, () => item.Payload switch
            {
                JsonSerializable json => GetSerializedSize(json.Source.WriteTo),
                _ => (int?)item.TryGetOrRecalculateLength()
            });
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
        recorder.RecordDiscardedBytes(reason, DataCategory.LogByte, () => GetSerializedSize(log.WriteTo));
    }

    public static void RecordDiscardedMetric(this IClientReportRecorder recorder, DiscardReason reason, SentryMetric metric)
    {
        recorder.RecordDiscardedEvent(reason, DataCategory.TraceMetric);
        recorder.RecordDiscardedBytes(reason, DataCategory.TraceMetricByte, () => GetSerializedSize(metric.WriteTo));
    }

    private static void RecordDiscardedBytes(this IClientReportRecorder recorder, DiscardReason reason, DataCategory category, Func<int?> getSize)
    {
        if (!recorder.IsEnabled)
        {
            return;
        }

        int? size;
        try
        {
            size = getSize();
        }
        catch (Exception)
        {
            // Serializing can run user code (ToString on attribute values), which mustn't break the drop path
            return;
        }

        if (size is { } bytes)
        {
            recorder.RecordDiscardedEvent(reason, category, bytes);
        }
    }

    private static int GetSerializedSize(Action<Utf8JsonWriter, IDiagnosticLogger?> write)
    {
        using var writer = new Utf8JsonWriter(Stream.Null);
        write(writer, null);
        writer.Flush();
        return (int)writer.BytesCommitted;
    }
}
