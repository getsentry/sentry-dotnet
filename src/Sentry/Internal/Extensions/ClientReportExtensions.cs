using Sentry.Protocol.Envelopes;

namespace Sentry.Internal.Extensions;

internal static class ClientReportExtensions
{
    public static void RecordDiscardedEvents(this IClientReportRecorder recorder, DiscardReason reason, Envelope envelope)
    {
        foreach (var item in envelope.Items)
        {
            recorder.RecordDiscardedEvents(reason, item);
        }
    }

    public static void RecordDiscardedEvents(this IClientReportRecorder recorder, DiscardReason reason, EnvelopeItem item)
    {
        recorder.RecordDiscardedEvent(reason, item.DataCategory, item.ItemCount);
        if (item.DataCategory.Equals(DataCategory.Transaction))
        {
            if (item.Payload is JsonSerializable { Source: SentryTransaction transaction })
            {
                // Span count + 1 (transaction/root span)
                recorder.RecordDiscardedEvent(reason, DataCategory.Span, transaction.Spans.Count + 1);
            }
        }
    }
}
