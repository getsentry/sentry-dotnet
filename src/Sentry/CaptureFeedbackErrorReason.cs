namespace Sentry;

/// <summary>
/// Result code for <see cref="ISentryClient.CaptureFeedback"/> requests
/// </summary>
public enum CaptureFeedbackResult
{
    /// <summary>
    /// <para>
    /// The feedback passed validation, was not dropped by an event processor or the <c>BeforeSendFeedback</c>
    /// callback, and was queued for sending by the background worker.
    /// </para>
    /// <para>
    /// This does not mean the feedback has been sent to or received by Sentry. Sending happens asynchronously
    /// and can still fail, for example due to network errors, rate limiting or the application exiting
    /// before the queue is flushed. Call <see cref="SentrySdk.FlushAsync()"/> to wait for queued items to be sent.
    /// It waits up to <see cref="SentryOptions.FlushTimeout"/> and doesn't report whether sending succeeded.
    /// </para>
    /// </summary>
    Success,
    /// <summary>
    /// <para>
    /// An unknown error occurred (enable debug mode and check the logs for details).
    /// </para>
    /// <para>
    /// Possible causes:
    /// <list type="bullet">
    ///   <item>
    ///     <description>An exception from the configureScope callback</description>
    ///   </item>
    ///   <item>
    ///     <description>The background worker's queue was full, so the envelope could not be queued for sending</description>
    ///   </item>
    ///   <item>
    ///     <description>An attempt to send feedback while the application is shutting down</description>
    ///   </item>
    ///   <item>
    ///     <description>Something more mysterious...</description>
    ///   </item>
    /// </list>
    /// </para>
    /// </summary>
    UnknownError,
    /// <summary>
    /// Capture failed because Sentry is disabled (very likely an empty DSN was provided when initialising the SDK).
    /// </summary>
    DisabledHub,
    /// <summary>
    /// Capture failed because the <see cref="SentryFeedback.Message"/> message is empty.
    /// </summary>
    EmptyMessage,
    /// <summary>
    /// The <see cref="SentryFeedback"/> was discarded by an event processor.
    /// </summary>
    DroppedByEventProcessor,
    /// <summary>
    /// The <see cref="SentryFeedback"/> was discarded by the <c>BeforeSendFeedback</c> callback
    /// either by returning null or by throwing an exception.
    /// </summary>
    DroppedByBeforeSendFeedback,
}
