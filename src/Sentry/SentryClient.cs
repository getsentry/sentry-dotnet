using Sentry.Extensibility;
using Sentry.Internal;
using Sentry.Protocol.Envelopes;

namespace Sentry;

/// <summary>
/// Sentry client used to send events to Sentry.
/// </summary>
/// <remarks>
/// This client captures events by queueing those to its
/// internal background worker which sends events to Sentry.
/// </remarks>
/// <inheritdoc cref="ISentryClient" />
/// <inheritdoc cref="IDisposable" />
public class SentryClient : ISentryClient, IDisposable
{
    private readonly SentryOptions _options;
    private readonly BackpressureMonitor? _backpressureMonitor;
    private readonly ISessionManager _sessionManager;
    private readonly RandomValuesFactory _randomValuesFactory;
    private readonly Enricher _enricher;

    internal IBackgroundWorker Worker { get; }

    internal SentryOptions Options => _options;

    /// <summary>
    /// Whether the client is enabled.
    /// </summary>
    /// <inheritdoc />
    public bool IsEnabled => true;

    /// <summary>
    /// Creates a new instance of <see cref="SentryClient"/>.
    /// </summary>
    /// <param name="options">The configuration for this client.</param>
    public SentryClient(SentryOptions options)
        : this(options, null, null, null) { }

    internal SentryClient(
        SentryOptions options,
        IBackgroundWorker? worker = null,
        RandomValuesFactory? randomValuesFactory = null,
        ISessionManager? sessionManager = null,
        BackpressureMonitor? backpressureMonitor = null)
    {
        ArgumentNullException.ThrowIfNull(options);

        _options = options;
        _backpressureMonitor = backpressureMonitor;
        _randomValuesFactory = randomValuesFactory ?? new SynchronizedRandomValuesFactory();
        _sessionManager = sessionManager ?? new GlobalSessionManager(options);
        _enricher = new Enricher(options);

        options.SetupLogging(); // Only relevant if this client wasn't created as a result of calling Init

        if (worker == null)
        {
            var composer = new SdkComposer(options, backpressureMonitor);
            Worker = composer.CreateBackgroundWorker();
        }
        else
        {
            options.LogDebug("Worker of type {0} was provided via Options.", worker.GetType().Name);
            Worker = worker;
        }
    }

    /// <inheritdoc />
    public SentryId CaptureEvent(SentryEvent? @event, Scope? scope = null, SentryHint? hint = null)
    {
        if (@event == null)
        {
            return SentryId.Empty;
        }

        try
        {
            return DoSendEvent(@event, hint, scope);
        }
        catch (Exception e)
        {
            _options.LogError(e, "An error occurred when capturing the event '{0}'.", @event.EventId);
            return SentryId.Empty;
        }
    }

    /// <inheritdoc />
    public SentryId CaptureFeedback(SentryFeedback feedback, out CaptureFeedbackResult result,
        Scope? scope = null, SentryHint? hint = null)
    {
        if (string.IsNullOrEmpty(feedback.Message))
        {
            _options.LogWarning("Feedback dropped due to empty message.");
            result = CaptureFeedbackResult.EmptyMessage;
            return SentryId.Empty;
        }

        scope ??= new Scope(_options);
        hint ??= new SentryHint();
        hint.AddAttachmentsFromScope(scope);

        _options.LogInfo("Capturing feedback: '{0}'.", feedback.Message);

        var evt = new SentryEvent { Level = SentryLevel.Info };
        evt.Contexts.Feedback = feedback;
        // type: 'feedback',

        // Evaluate and copy before invoking the callback
        scope.Evaluate();
        scope.Apply(evt);

        if (scope.Level != null && scope.Level != SentryLevel.Info)
        {
            // Level on scope takes precedence over the one on event
            _options.LogInfo("Overriding level set on feedback event '{0}' with level set on scope '{1}'.", evt.Level, scope.Level);
            evt.Level = scope.Level;
        }

        if (SentryEventHelper.ProcessEvent(evt, scope.GetAllEventProcessors(), hint, _options, DataCategory.Feedback)
            is not { } processedEvent)
        {
            result = CaptureFeedbackResult.DroppedByEventProcessor;
            return SentryId.Empty;  // Dropped by an event processor
        }

        if (SentryEventHelper.DoBeforeSendFeedback(processedEvent, hint, _options) is not { } feedbackEvent)
        {
            result = CaptureFeedbackResult.DroppedByBeforeSendFeedback;
            return SentryId.Empty;
        }

        processedEvent = feedbackEvent;

        var attachments = hint.Attachments.ToList();
        var envelope = Envelope.FromFeedback(processedEvent, attachments, scope.SessionUpdate, _options.DiagnosticLogger);
        if (CaptureEnvelope(envelope))
        {
            result = CaptureFeedbackResult.Success;
            return processedEvent.EventId;
        }
        result = CaptureFeedbackResult.UnknownError;
        return SentryId.Empty;
    }

    /// <inheritdoc />
    public void CaptureTransaction(SentryTransaction transaction) => CaptureTransaction(transaction, null, null);

    /// <inheritdoc />
    public void CaptureTransaction(SentryTransaction transaction, Scope? scope, SentryHint? hint)
    {
        if (transaction.SpanId.Equals(SpanId.Empty))
        {
            _options.LogWarning("Transaction dropped due to empty id.");
            return;
        }

        if (string.IsNullOrWhiteSpace(transaction.Name) ||
            string.IsNullOrWhiteSpace(transaction.Operation))
        {
            _options.LogWarning("Transaction discarded due to one or more required fields missing.");
            return;
        }

        // Unfinished transaction can only happen if the user calls this method instead of
        // transaction.Finish().
        // We still send these transactions over, but warn the user not to do it.
        if (!transaction.IsFinished)
        {
            _options.LogWarning("Capturing a transaction which has not been finished. " +
                                "Please call transaction.Finish() instead of hub.CaptureTransaction(transaction) " +
                                "to properly finalize the transaction and send it to Sentry.");
        }

        // Sampling decision MUST have been made at this point
        Debug.Assert(transaction.IsSampled is not null, "Attempt to capture transaction without sampling decision.");

        var spanCount = transaction.Spans.Count + 1; // 1 for each span + 1 for the transaction itself
        var isForSpotlightOnly = transaction.IsForSpotlightOnly;
        if (transaction.IsSampled is false && !isForSpotlightOnly)
        {
            _options.ClientReportRecorder.RecordDiscardedEvent(DiscardReason.SampleRate, DataCategory.Transaction);
            _options.ClientReportRecorder.RecordDiscardedEvent(DiscardReason.SampleRate, DataCategory.Span, spanCount);
            _options.LogDebug("Transaction dropped by sampling.");
            return;
        }

        // Applied after the sampling check so that a transaction which is sampled out is
        // still attributed to sampling, not to this filter. IgnoreTransactions is a built-in
        // filter, so its discards are recorded under EventProcessor (matching the exception
        // filter path and the JS inbound filters), not BeforeSend, which is reserved for the
        // user's BeforeSendTransaction callback.
        if (_options.IgnoreTransactions.MatchesSubstringOrRegex(transaction.Name))
        {
            RecordDiscardedTransaction(DiscardReason.EventProcessor, spanCount, isForSpotlightOnly);
            _options.LogInfo("Transaction dropped by IgnoreTransactions option.");
            return;
        }

        scope ??= new Scope(_options);
        hint ??= new SentryHint();
        hint.AddAttachmentsFromScope(scope);

        _options.LogInfo("Capturing transaction.");

        scope.Evaluate();
        scope.Apply(transaction);

        _enricher.Apply(transaction);

        var processedTransaction = transaction;
        foreach (var processor in scope.GetAllTransactionProcessors())
        {
            try
            {
                processedTransaction = processor.DoProcessTransaction(processedTransaction, hint);
            }
            catch (Exception e) when (processor is ISdkProcessor)
            {
                _options.LogError(e, "Transaction processor {0} threw an exception. Continuing with the remaining processors.", processor.GetType().Name);
            }
            catch (Exception e)
            {
                RecordDiscardedTransaction(DiscardReason.CallbackError, spanCount, isForSpotlightOnly);
                _options.LogError(e, "Transaction processor {0} threw an exception. The transaction will be dropped.", processor.GetType().Name);
                return;
            }

            if (processedTransaction == null) // Rejected transaction
            {
                RecordDiscardedTransaction(DiscardReason.EventProcessor, spanCount, isForSpotlightOnly);
                _options.LogInfo("Event dropped by processor {0}", processor.GetType().Name);
                return;
            }
        }

        processedTransaction = BeforeSendTransaction(processedTransaction, hint, spanCount, isForSpotlightOnly);
        if (processedTransaction is null) // Rejected transaction
        {
            return;
        }

        if (_options.DataCollectionResolver.RedactUrlCredentialsWithLegacyPiiGate)
        {
            processedTransaction.Redact();
        }

        // Keep null entries so the null-attachment guard in Envelope.FromTransaction handles them
        // (consistent with the event/feedback capture paths); dereferencing them here would throw.
        var attachments = hint.Attachments.Where(a => a is null || a.AddToTransactions).ToList();
        var envelope = Envelope.FromTransaction(processedTransaction, attachments, _options.DiagnosticLogger);
        if (isForSpotlightOnly)
        {
            _options.SpotlightTransport?.EnqueueForSpotlightOnly(envelope);
            return;
        }

        CaptureEnvelope(envelope);
    }

    private void RecordDiscardedTransaction(DiscardReason reason, int spanCount, bool isForSpotlightOnly)
    {
        if (isForSpotlightOnly)
        {
            return; // Already counted when sampling dropped it
        }

        _options.ClientReportRecorder.RecordDiscardedEvent(reason, DataCategory.Transaction);
        _options.ClientReportRecorder.RecordDiscardedEvent(reason, DataCategory.Span, spanCount);
    }

    private SentryTransaction? BeforeSendTransaction(SentryTransaction transaction, SentryHint hint, int spanCount,
        bool isForSpotlightOnly)
    {
        if (_options.BeforeSendTransactionInternal is null)
        {
            return transaction;
        }

        _options.LogDebug("Calling the BeforeSendTransaction callback");

        try
        {
            var processedTransaction = _options.BeforeSendTransactionInternal.Invoke(transaction, hint);
            if (processedTransaction is null) // Rejected transaction
            {
                RecordDiscardedTransaction(DiscardReason.BeforeSend, spanCount, isForSpotlightOnly);
                _options.LogInfo("Transaction dropped by BeforeSendTransaction callback.");
            }

            return processedTransaction;
        }
        catch (Exception e)
        {
            RecordDiscardedTransaction(DiscardReason.CallbackError, spanCount, isForSpotlightOnly);
            _options.LogError(e, "The BeforeSendTransaction callback threw an exception. The transaction will be dropped.");
            return null;
        }
    }

    /// <inheritdoc />
    public void CaptureSession(SessionUpdate sessionUpdate)
        => CaptureEnvelope(Envelope.FromSession(sessionUpdate));

    /// <inheritdoc />
    public SentryId CaptureCheckIn(
        string monitorSlug,
        CheckInStatus status,
        SentryId? sentryId = null,
        TimeSpan? duration = null,
        Scope? scope = null,
        Action<SentryMonitorOptions>? configureMonitorOptions = null)
    {
        scope ??= new Scope(_options);

        var traceId = scope.PropagationContext.TraceId;
        if (scope.Span is not null)
        {
            // Overwrite the traceId if there is a span active
            traceId = scope.Span.TraceId;
        }

        var checkIn = new SentryCheckIn(monitorSlug, status, sentryId)
        {
            Duration = duration,
            TraceId = traceId,
        };

        if (configureMonitorOptions is not null)
        {
            var monitorOptions = new SentryMonitorOptions();
            configureMonitorOptions.Invoke(monitorOptions);
            checkIn.MonitorOptions = monitorOptions;
        }

        _enricher.Apply(checkIn, scope);

        return CaptureEnvelope(Envelope.FromCheckIn(checkIn))
            ? checkIn.Id
            : SentryId.Empty;
    }

    /// <summary>
    /// Flushes events asynchronously.
    /// </summary>
    /// <param name="timeout">How long to wait for flush to finish.</param>
    /// <returns>A task to await for the flush operation.</returns>
    public Task FlushAsync(TimeSpan timeout) => _options.SpotlightTransport is { } spotlight
        ? Task.WhenAll(Worker.FlushAsync(timeout), spotlight.FlushAsync(timeout))
        : Worker.FlushAsync(timeout);

    private SentryId DoSendEvent(SentryEvent @event, SentryHint? hint, Scope? scope)
    {
        var filteredExceptions = ApplyExceptionFilters(@event.Exception, out var filterThrew);
        if (filterThrew)
        {
            return SentryId.Empty;
        }

        if (filteredExceptions?.Count > 0)
        {
            _options.ClientReportRecorder.RecordDiscardedEvent(DiscardReason.EventProcessor, DataCategory.Error);
            _options.LogInfo("Event was dropped by one or more exception filters for exception(s): {0}",
                string.Join(", ", filteredExceptions.Select(e => e.GetType()).Distinct()));
            return SentryId.Empty;
        }

        scope ??= new Scope(_options);
        hint ??= new SentryHint();
        hint.AddAttachmentsFromScope(scope);

        _options.LogInfo("Capturing event.");

        // Evaluate and copy before invoking the callback
        scope.Evaluate();
        scope.Apply(@event);

        if (scope.Level != null)
        {
            // Level on scope takes precedence over the one on event
            _options.LogInfo("Overriding level set on event '{0}' with level set on scope '{1}'.", @event.Level, scope.Level);
            @event.Level = scope.Level;
        }

        if (@event.Exception != null)
        {
            // Depends on Options instead of the processors to allow application adding new processors
            // after the SDK is initialized. Useful for example once a DI container is up
            foreach (var processor in scope.GetAllExceptionProcessors())
            {
                try
                {
                    processor.Process(@event.Exception, @event);
                }
                catch (Exception e) when (processor is ISdkProcessor)
                {
                    _options.LogError(e, "Exception processor {0} threw an exception. Continuing with the remaining processors.", processor.GetType().Name);
                }
                catch (Exception e)
                {
                    _options.ClientReportRecorder.RecordDiscardedEvent(DiscardReason.CallbackError, DataCategory.Error);
                    _options.LogError(e, "Exception processor {0} threw an exception. The event will be dropped.", processor.GetType().Name);
                    return SentryId.Empty;
                }
            }
        }

        if (SentryEventHelper.ProcessEvent(@event, scope.GetAllEventProcessors(), hint, _options, DataCategory.Error)
            is not { } processedEvent)
        {
            return SentryId.Empty;  // Dropped by an event processor
        }

        processedEvent = SentryEventHelper.DoBeforeSend(processedEvent, hint, _options);
        if (processedEvent == null)
        {
            return SentryId.Empty; // Dropped by BeforeSend callback
        }

        var exceptionType = processedEvent.GetExceptionType();
        switch (exceptionType)
        {
            case SentryEvent.ExceptionType.UnhandledNonTerminal:
                _options.LogDebug("Marking session as 'Unhandled', due to non-terminal unhandled exception.");
                _sessionManager.MarkSessionAsUnhandled();
                break;

            case SentryEvent.ExceptionType.UnhandledTerminal:
                _options.LogDebug("Ending session as 'Crashed', due to unhandled exception.");
                scope.SessionUpdate = _sessionManager.EndSession(SessionEndStatus.Crashed);
                break;

            case SentryEvent.ExceptionType.Handled:
                _options.LogDebug("Updating session by reporting an error.");
                scope.SessionUpdate = _sessionManager.ReportError();
                break;
        }

        if (_options.SampleRate != null)
        {
            var sampleRate = _options.SampleRate.Value;
            var downsampledRate = sampleRate * _backpressureMonitor.GetDownsampleFactor();
            var sampleRand = _randomValuesFactory.NextDouble();
            if (sampleRand >= downsampledRate)
            {
                // If sampling out is only a result of the downsampling then we specify the reason as backpressure
                // management... otherwise the event would have been sampled out anyway, so it's just regular sampling.
                var reason = sampleRand < sampleRate ? DiscardReason.Backpressure : DiscardReason.SampleRate;
                _options.ClientReportRecorder.RecordDiscardedEvent(reason, DataCategory.Error);
                _options.LogDebug("Event sampled out.");
                SendToSpotlightOnly(processedEvent, hint);
                return SentryId.Empty;
            }
        }
        else
        {
            _options.LogDebug("Event sampled in.");
        }

        if (_options.DataCollectionResolver.RedactUrlCredentialsWithLegacyPiiGate)
        {
            processedEvent.Redact();
        }

        CaptureReplay(processedEvent, scope);

        var attachments = hint.Attachments.ToList();
        var envelope = Envelope.FromEvent(processedEvent, attachments, scope.SessionUpdate, _options.DiagnosticLogger);
        if (CaptureEnvelope(envelope))
        {
#if SENTRY_UNITY
            @event.IsCaptured = true; // See SentryEvent.Unity.cs for more details.
#endif
            return processedEvent.EventId;
        }
        return SentryId.Empty;
    }

    private void SendToSpotlightOnly(SentryEvent @event, SentryHint hint)
    {
        if (_options.SpotlightTransport is not { } spotlight)
        {
            return;
        }

        if (_options.DataCollectionResolver.RedactUrlCredentialsWithLegacyPiiGate)
        {
            @event.Redact();
        }

        var attachments = hint.Attachments.ToList();
        spotlight.EnqueueForSpotlightOnly(Envelope.FromEvent(@event, attachments, logger: _options.DiagnosticLogger));
    }

    // The DSC cached on the propagation context only has the replay that was active when it was created.
    private void CaptureReplay(SentryEvent @event, Scope scope)
    {
        var replaySession = _options.ReplaySession ?? ReplaySession.PlatformDefault;
        if (replaySession is null)
        {
            return;
        }

        SentryId? replayId;
        try
        {
            if (@event.SentryExceptions?.Any() == true)
            {
                replayId = replaySession.CaptureReplay(@event);
                if (replayId is { } capturedId && capturedId != SentryId.Empty)
                {
                    SetMissingReplayId(scope.Transaction, capturedId);
                }
            }
            else
            {
                replayId = replaySession.ActiveReplayId;
            }
        }
        catch (Exception e)
        {
            _options.LogError(e, "Failed to capture the replay for event '{0}'.", @event.EventId);
            return;
        }

        if (@event.DynamicSamplingContext is not { IsEmpty: false } dsc)
        {
            return;
        }

        var replayIdValue = replayId is { } id && id != SentryId.Empty ? id.ToString() : null;
        dsc.Items.TryGetValue("replay_id", out var currentValue);
        if (currentValue == replayIdValue)
        {
            return;
        }

        // The event's DSC is shared with the propagation context and queued envelopes, so the event gets its own copy.
        dsc = dsc.Clone();
        if (replayIdValue is not null)
        {
            dsc.SetReplayId(replayId!.Value);
        }
        else
        {
            dsc.RemoveReplayId();
        }
        @event.DynamicSamplingContext = dsc;
    }

    // Envelopes of earlier errors in the transaction may still hold its DSC, so the transaction gets a copy.
    private static void SetMissingReplayId(ITransactionTracer? transaction, SentryId replayId)
    {
        if (transaction?.GetDynamicSamplingContext() is not { IsEmpty: false } dsc || dsc.Items.ContainsKey("replay_id"))
        {
            return;
        }

        dsc = dsc.Clone();
        dsc.SetReplayId(replayId);
        transaction.SetDynamicSamplingContext(dsc);
    }

    private IReadOnlyCollection<Exception>? ApplyExceptionFilters(Exception? exception, out bool filterThrew)
    {
        filterThrew = false;
        var filters = _options.ExceptionFilters;
        if (exception == null || filters == null || filters.Count == 0)
        {
            // There was nothing to filter.
            return null;
        }

        foreach (var filter in filters)
        {
            try
            {
                if (filter.Filter(exception))
                {
                    // The event should be filtered based on the given exception
                    return new[] { exception };
                }
            }
            catch (Exception e)
            {
                _options.ClientReportRecorder.RecordDiscardedEvent(DiscardReason.CallbackError, DataCategory.Error);
                _options.LogError(e, "Exception filter {0} threw an exception. The event will be dropped.", filter.GetType().Name);
                filterThrew = true;
                return null;
            }
        }

        if (exception is AggregateException aggregate)
        {
            // Flatten the tree of aggregates such that all the inner exceptions are non-aggregates.
            var innerExceptions = aggregate.Flatten().InnerExceptions;
            foreach (var innerException in innerExceptions)
            {
                if (ApplyExceptionFilters(innerException, out filterThrew) == null)
                {
                    return null;
                }
            }

            // All inner exceptions matched a filter, so the event should be filtered.
            return innerExceptions;
        }

        // The event should not be filtered.
        return null;
    }

    /// <inheritdoc cref="ISentryClient.CaptureEnvelope"/>
    public bool CaptureEnvelope(Envelope envelope)
    {
        if (Worker.EnqueueEnvelope(envelope))
        {
            _options.LogInfo("Envelope queued up: '{0}'", envelope.TryGetEventId(_options.DiagnosticLogger));
            return true;
        }

        _options.LogWarning(
            "The attempt to queue the event failed. Items in queue: '{0}'",
            Worker.QueuedItems);

        return false;
    }

    /// <summary>
    /// Disposes this client
    /// </summary>
    public void Dispose()
    {
        _options.LogDebug("Flushing SentryClient.");

        try
        {
            // Worker should empty its queue until SentryOptions.ShutdownTimeout
            FlushAsync(_options.ShutdownTimeout).ConfigureAwait(false).GetAwaiter().GetResult();
        }
        catch
        {
            _options.LogDebug("Failed to wait on worker to flush");
        }
    }
}
