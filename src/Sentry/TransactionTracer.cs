using Sentry.Extensibility;
using Sentry.Internal;
using Sentry.Protocol;

namespace Sentry;

/// <summary>
/// Transaction tracer.
/// </summary>
public sealed class TransactionTracer : IBaseTracer, ITransactionTracer
{
    private readonly IHub _hub;
    private readonly SentryOptions? _options;
    private readonly Timer? _idleTimer;
    private readonly SentryStopwatch _stopwatch = SentryStopwatch.StartNew();
    private InterlockedBoolean _hasFinished;

    private InterlockedBoolean _cancelIdleTimeout;

    private readonly Instrumenter _instrumenter = Instrumenter.Sentry;

    bool IBaseTracer.IsOtelInstrumenter => _instrumenter == Instrumenter.OpenTelemetry;

    /// <inheritdoc />
    public SpanId SpanId
    {
        get => Contexts.Trace.SpanId;
        private set => Contexts.Trace.SpanId = value;
    }

    // A transaction normally does not have a parent because it represents
    // the top node in the span hierarchy.
    // However, a transaction may also be continued from a trace header
    // (i.e. when another service sends a request to this service),
    // in which case the newly created transaction refers to the incoming
    // transaction as the parent.

    /// <inheritdoc />
    public SpanId? ParentSpanId { get; }

    /// <inheritdoc />
    public SentryId TraceId
    {
        get => Contexts.Trace.TraceId;
        private set => Contexts.Trace.TraceId = value;
    }

    /// <inheritdoc cref="ITransactionTracer.Name" />
    public string Name { get; set; }

    /// <inheritdoc cref="ITransactionContext.NameSource" />
    public TransactionNameSource NameSource { get; set; }

    /// <inheritdoc cref="ITransactionTracer.IsParentSampled" />
    public bool? IsParentSampled { get; set; }

    /// <inheritdoc />
    public string? Platform { get; set; } = SentryConstants.Platform;

    /// <inheritdoc />
    public string? Release { get; set; }

    /// <inheritdoc />
    public string? Distribution { get; set; }

    /// <inheritdoc />
    public DateTimeOffset StartTimestamp { get; internal set; }

    /// <inheritdoc />
    public DateTimeOffset? EndTimestamp { get; internal set; }

    /// <inheritdoc cref="ISpan.Operation" />
    public string Operation
    {
        get => Contexts.Trace.Operation;
        set => Contexts.Trace.Operation = value;
    }

    /// <inheritdoc cref="ISpan.Description" />
    public string? Description { get; set; }

    /// <inheritdoc cref="ISpan.Status" />
    public SpanStatus? Status
    {
        get => Contexts.Trace.Status;
        set => Contexts.Trace.Status = value;
    }

    /// <inheritdoc />
    public bool? IsSampled => DiscardReason is null;

    /// <summary>
    /// Why sampling dropped this transaction. Such a transaction is only recorded for Spotlight.
    /// See <see cref="SentryOptions.RecordUnsampledTransactions"/>.
    /// </summary>
    internal DiscardReason? DiscardReason { get; init; }

    /// <summary>
    /// The sample rate used for this transaction.
    /// </summary>
    public double? SampleRate { get; internal set; }

    internal double? SampleRand { get; set; }

    /// <inheritdoc />
    public SentryLevel? Level { get; set; }

    private SentryRequest? _request;

    /// <inheritdoc />
    public SentryRequest Request
    {
        get => _request ??= new SentryRequest();
        set => _request = value;
    }

    private readonly SentryContexts _contexts = new();

    /// <inheritdoc />
    public SentryContexts Contexts
    {
        get => _contexts;
        set => _contexts.ReplaceWith(value);
    }

    private SentryUser? _user;

    /// <inheritdoc />
    public SentryUser User
    {
        get => _user ??= new SentryUser();
        set => _user = value;
    }

    /// <inheritdoc />
    public string? Environment { get; set; }

    // This field exists on SentryEvent and Scope, but not on Transaction
    string? IEventLike.TransactionName
    {
        get => Name;
        set => Name = value ?? "";
    }

    /// <inheritdoc />
    public SdkVersion Sdk { get; internal set; } = new();

    private IReadOnlyList<string>? _fingerprint;

    /// <inheritdoc />
    public IReadOnlyList<string> Fingerprint
    {
        get => _fingerprint ?? Array.Empty<string>();
        set => _fingerprint = value;
    }

    private readonly ConcurrentBagLite<Breadcrumb> _breadcrumbs = new();

    /// <inheritdoc />
    public IReadOnlyCollection<Breadcrumb> Breadcrumbs => _breadcrumbs;

    /// <inheritdoc />
    [Obsolete("Use Data")]
    public IReadOnlyDictionary<string, object?> Extra => _contexts.Trace.Data;

    /// <inheritdoc />
    public IReadOnlyDictionary<string, object?> Data => _contexts.Trace.Data;

    private readonly ConcurrentDictionary<string, string> _tags = new();

    /// <inheritdoc />
    public IReadOnlyDictionary<string, string> Tags => _tags;

    private readonly ConcurrentBagLite<ISpan> _spans = new();
    private int _startedSpanCount;

    /// <inheritdoc />
    public IReadOnlyCollection<ISpan> Spans => _spans;

    private readonly ConcurrentDictionary<string, Measurement> _measurements = new();

    /// <inheritdoc />
    public IReadOnlyDictionary<string, Measurement> Measurements => _measurements;

    /// <inheritdoc />
    public bool IsFinished => EndTimestamp is not null;

    internal DynamicSamplingContext? DynamicSamplingContext { get; set; }

    internal ITransactionProfiler? TransactionProfiler { get; set; }

    /// <summary>
    /// Used by the Sentry.OpenTelemetry.SentrySpanProcessor to mark a transaction as a Sentry request. Ideally we wouldn't
    /// create this transaction but since we can't avoid doing that, once we detect that it's a Sentry request we mark it
    /// as such so that we can prevent finishing the transaction tracer when idle timeout elapses and the TransactionTracer gets converted into
    /// a Transaction.
    /// </summary>
    internal bool IsSentryRequest { get; set; }

    /// <summary>
    /// Initializes an instance of <see cref="TransactionTracer"/>.
    /// </summary>
    public TransactionTracer(IHub hub, ITransactionContext context) : this(hub, context, null)
    {
    }

    /// <summary>
    /// Initializes an instance of <see cref="SentryTransaction"/>.
    /// </summary>
    internal TransactionTracer(IHub hub, string name, string operation, TransactionNameSource nameSource = TransactionNameSource.Custom)
    {
        _hub = hub;
        _options = _hub.GetSentryOptions();
        Name = name;
        NameSource = nameSource;
        SpanId = SpanId.Create();
        TraceId = SentryId.Create();
        Operation = operation;
        StartTimestamp = _stopwatch.StartDateTimeOffset;
    }

    /// <summary>
    /// Initializes an instance of <see cref="TransactionTracer"/>.
    /// </summary>
    internal TransactionTracer(IHub hub, ITransactionContext context, TimeSpan? idleTimeout = null)
    {
        _hub = hub;
        _options = _hub.GetSentryOptions();
        Name = context.Name;
        NameSource = context.NameSource;
        Operation = context.Operation;
        SpanId = context.SpanId;
        ParentSpanId = context.ParentSpanId;
        TraceId = context.TraceId;
        Description = context.Description;
        Status = context.Status;
        StartTimestamp = _stopwatch.StartDateTimeOffset;

        if (context is TransactionContext transactionContext)
        {
            _instrumenter = transactionContext.Instrumenter;
            Origin = transactionContext.Origin;
        }

        // Set idle timer only if an idle timeout has been provided directly
        if (idleTimeout.HasValue)
        {
            _cancelIdleTimeout = true;  // Timer will be cancelled once, atomically setting this back to false
            _idleTimer = new Timer(state =>
            {
                if (state is not TransactionTracer transactionTracer)
                {
                    _options?.LogDebug(
                        $"Idle timeout callback received nor non-TransactionTracer state. " +
                        "Unable to finish transaction automatically."
                    );
                    return;
                }

                transactionTracer.Finish(Status ?? SpanStatus.Ok);
            }, this, idleTimeout.Value, Timeout.InfiniteTimeSpan);
        }
    }

    /// <inheritdoc />
    public void AddBreadcrumb(Breadcrumb breadcrumb) => _breadcrumbs.Add(breadcrumb);

    /// <inheritdoc />
    [Obsolete("Use SetData")]
    public void SetExtra(string key, object? value) => _contexts.Trace.SetData(key, value);

    /// <inheritdoc />
    public void SetData(string key, object? value) => _contexts.Trace.SetData(key, value);

    /// <inheritdoc />
    public void SetTag(string key, string value) => _tags[key] = value;

    /// <inheritdoc />
    public void UnsetTag(string key) => _tags.TryRemove(key, out _);

    /// <inheritdoc />
    public void SetMeasurement(string name, Measurement measurement) => _measurements[name] = measurement;

    /// <inheritdoc />
    public ISpan StartChild(string operation) => StartChild(spanId: null, parentSpanId: SpanId, operation);

    internal ISpan StartChild(SpanId? spanId, SpanId parentSpanId, string operation,
        Instrumenter instrumenter = Instrumenter.Sentry)
    {
        var span = new SpanTracer(_hub, this, SpanId.Create(), parentSpanId, TraceId, operation, instrumenter: instrumenter);
        if (spanId is { } id)
        {
            span.SpanId = id;
        }

        AddChildSpan(span);
        return span;
    }

    /// <summary>
    /// Leaves one span out of the client report, if this transaction is only recorded for Spotlight.
    /// </summary>
    internal void ExcludeSpanFromClientReport() => Interlocked.Decrement(ref _startedSpanCount);

    private void AddChildSpan(SpanTracer span)
    {
        if (DiscardReason is not null)
        {
            Interlocked.Increment(ref _startedSpanCount); // For the client report, so it includes spans over the limit
        }

        // Limit spans to 1000
        var isOutOfLimit = _spans.Count >= 1000;
        span.IsSampled = isOutOfLimit ? false : IsSampled;

        if (!isOutOfLimit)
        {
            _spans.Add(span);
            _activeSpanTracker.Push(span);
        }
    }

    private class LastActiveSpanTracker
    {
        private readonly Lock _lock = new();

        private readonly Lazy<Stack<ISpan>> _trackedSpans = new();
        private Stack<ISpan> TrackedSpans => _trackedSpans.Value;

        public void Push(ISpan span)
        {
            lock (_lock)
            {
                TrackedSpans.Push(span);
            }
        }

        public ISpan? PeekActive()
        {
            lock (_lock)
            {
                while (TrackedSpans.Count > 0)
                {
                    // Stop tracking inactive spans
                    var span = TrackedSpans.Peek();
                    if (!span.IsFinished)
                    {
                        return span;
                    }
                    TrackedSpans.Pop();
                }
                return null;
            }
        }

        public void Clear()
        {
            lock (_lock)
            {
                TrackedSpans.Clear();
            }
        }
    }
    private readonly LastActiveSpanTracker _activeSpanTracker = new LastActiveSpanTracker();

    /// <inheritdoc />
    public ISpan? GetLastActiveSpan() => _activeSpanTracker.PeekActive();

    /// <inheritdoc />
    public void Finish()
    {
        if (_hasFinished.Exchange(true))
        {
            return;
        }

        _options?.LogDebug("Attempting to finish Transaction '{0}'.", SpanId);
        if (_cancelIdleTimeout.Exchange(false) == true)
        {
            _options?.LogDebug("Disposing of idle timer for Transaction '{0}'.", SpanId);
            _idleTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _idleTimer?.Dispose();
        }

        if (IsSentryRequest)
        {
            // Normally we wouldn't start transactions for Sentry requests but when instrumenting with OpenTelemetry
            // we are only able to determine whether it's a sentry request or not when closing a span... we leave these
            // to be garbage collected and we don't want idle timers triggering on them
            _options?.LogDebug("Transaction '{0}' is a Sentry Request. Don't complete.", SpanId);
            return;
        }

        TransactionProfiler?.Finish();
        Status ??= SpanStatus.Ok;
        EndTimestamp ??= _stopwatch.CurrentDateTimeOffset;
        _options?.LogDebug("Finished Transaction '{0}'.", SpanId);

        // Clear the transaction from the scope and regenerate the Propagation Context
        // We do this so new events don't have a trace context that is "older" than the transaction that just finished
        _hub.ConfigureScope(static (scope, transactionTracer) =>
        {
            scope.ResetTransaction(transactionTracer);
            if (transactionTracer.DiscardReason is not null)
            {
                // An UnsampledTransaction starts a new trace even if it isn't on the scope
                scope.SetPropagationContext(new SentryPropagationContext());
            }
        }, this);

        // Counted like an UnsampledTransaction, so that Spotlight doesn't change the client reports
        if (DiscardReason is { } discardReason)
        {
            _options?.ClientReportRecorder.RecordDiscardedEvent(discardReason, DataCategory.Transaction);
            _options?.ClientReportRecorder.RecordDiscardedEvent(discardReason, DataCategory.Span, _startedSpanCount + 1);
        }

        // Client decides whether to discard this transaction based on sampling
        _hub.CaptureTransaction(new SentryTransaction(this));

        // Release tracked spans
        ReleaseSpans();
    }

    /// <inheritdoc />
    public void Finish(SpanStatus status)
    {
        Status = status;
        Finish();
    }

    /// <inheritdoc />
    public void Finish(Exception exception, SpanStatus status)
    {
        _hub.BindException(exception, this);
        Finish(status);
    }

    /// <inheritdoc />
    public void Finish(Exception exception) =>
        Finish(exception, SpanStatusConverter.FromException(exception));

    /// <inheritdoc />
    public SentryTraceHeader GetTraceHeader() => new(TraceId, SpanId, IsSampled);

    /// <inheritdoc />
    public string? Origin
    {
        get => Contexts.Trace.Origin;
        internal set => Contexts.Trace.Origin = value;
    }

    private void ReleaseSpans()
    {
        _spans.Clear();
        _activeSpanTracker.Clear();
    }

    /// <summary>
    /// <para>
    /// Automatically finishes the transaction with a status of <see cref="SpanStatus.Ok" /> at the end of a
    /// <c>using</c> block, if it has not already been finished.
    /// </para>
    /// <para>
    /// This is the equivalent of calling <see cref="Finish()" /> when the transaction passes out of scope.
    /// </para>
    /// </summary>
    /// <remarks>This is a convenience method only. Disposing is not required.</remarks>
    public void Dispose()
    {
        Finish();
    }
}
