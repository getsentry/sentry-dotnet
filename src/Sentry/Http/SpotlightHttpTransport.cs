using Sentry.Extensibility;
using Sentry.Infrastructure;
using Sentry.Internal.Extensions;
using Sentry.Internal.Http;
using Sentry.Protocol.Envelopes;

namespace Sentry.Http;

internal class SpotlightHttpTransport : ITransport
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(2);
    internal const int MaxSpotlightOnlyItems = 100;

    private readonly ITransport _inner;
    private readonly SentryOptions _options;
    private readonly HttpClient _httpClient;
    private readonly Uri _spotlightUrl;
    private readonly ISystemClock _clock;
    private readonly ExponentialBackoff _backoff;

    private readonly Lock _spotlightOnlyLock = new();
    private Task _spotlightOnlyTask = Task.CompletedTask;
    private int _spotlightOnlyCount;

    public SpotlightHttpTransport(ITransport inner, SentryOptions options, HttpClient httpClient, Uri spotlightUrl, ISystemClock clock)
    {
        _options = options;
        _httpClient = httpClient;
        _spotlightUrl = spotlightUrl;
        _inner = inner;
        _clock = clock;
        _backoff = new ExponentialBackoff(clock);
    }

    public Action<string> WriteToStandardError { get; set; } = Console.Error.WriteLine;

    public async Task SendEnvelopeAsync(Envelope envelope, CancellationToken cancellationToken = default)
    {
        var sentryTask = _inner.SendEnvelopeAsync(envelope, cancellationToken);

        await SendToSpotlightAsync(envelope, cancellationToken).ConfigureAwait(false);

        // await the Sentry request before returning
        await sentryTask.ConfigureAwait(false);
    }

    /// <summary>
    /// Queues an envelope that sampling dropped, so that only Spotlight gets it.
    /// </summary>
    /// <remarks>
    /// This doesn't use the background worker. There, these envelopes could push out ones for Sentry, and would count
    /// towards client reports and backpressure.
    /// </remarks>
    public void EnqueueForSpotlightOnly(Envelope envelope)
    {
        lock (_spotlightOnlyLock)
        {
            if (_spotlightOnlyCount >= MaxSpotlightOnlyItems)
            {
                _options.LogDebug("Discarding envelope for Spotlight because too many are waiting.");
                envelope.Dispose();
                return;
            }

            _spotlightOnlyCount++;
            var previous = _spotlightOnlyTask;
            _spotlightOnlyTask = Task.Run(() => SendAfterAsync(previous, envelope));
        }
    }

    /// <summary>
    /// Waits for the envelopes from <see cref="EnqueueForSpotlightOnly"/>.
    /// </summary>
    public async Task FlushAsync(TimeSpan timeout)
    {
        Task pending;
        lock (_spotlightOnlyLock)
        {
            pending = _spotlightOnlyTask;
        }

        using var timeoutSource = new CancellationTokenSource();
        timeoutSource.CancelAfterSafe(timeout);
        await Task.WhenAny(pending, Task.Delay(Timeout.Infinite, timeoutSource.Token)).ConfigureAwait(false);
    }

    private async Task SendAfterAsync(Task previous, Envelope envelope)
    {
        await previous.ConfigureAwait(false);
        try
        {
            using (envelope)
            {
                await SendToSpotlightAsync(envelope, CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (Exception e)
        {
            // The next envelope and FlushAsync wait for this task, so it must not fail
            _options.LogError(e, "Failed sending envelope to Spotlight.");
        }
        finally
        {
            lock (_spotlightOnlyLock)
            {
                _spotlightOnlyCount--;
            }
        }
    }

    private async Task SendToSpotlightAsync(Envelope envelope, CancellationToken cancellationToken)
    {
        if (_backoff.ShouldAttempt())
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(RequestTimeout);

                using var request = CreateRequest(envelope);
                using var response = await _httpClient.SendAsync(request, timeout.Token).ConfigureAwait(false);
                _options.LogDebug("Sent envelope to Spotlight. Status code: {0}", response.StatusCode);

                _backoff.RecordSuccess();
            }
            catch (Exception e)
            {
                int failureCount = _backoff.RecordFailure();
                if (failureCount == 1)
                {
                    LogFailure(e);
                }
            }
        }
    }

    private HttpRequestMessage CreateRequest(Envelope envelope) => new()
    {
        RequestUri = _spotlightUrl,
        Method = HttpMethod.Post,
        Content = new EnvelopeHttpContent(envelope, _options.DiagnosticLogger, _clock)
        { Headers = { ContentType = MediaTypeHeaderValue.Parse("application/x-sentry-envelope") } }
    };

    private void LogFailure(Exception e)
    {
        if (_options.DiagnosticLogger is null)
        {
            WriteToStandardError($"[Sentry] Failed sending envelope to Spotlight at {_spotlightUrl}: {e.Message}");
            return;
        }

        _options.LogError(e, "Failed sending envelope to Spotlight.");
    }

    private class ExponentialBackoff
    {
        private static readonly TimeSpan InitialRetryDelay = TimeSpan.FromSeconds(1);
        private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(60);

        private readonly ISystemClock _clock;

        private readonly Lock _lock = new();
        private TimeSpan _retryDelay = InitialRetryDelay;
        private DateTimeOffset _retryAfter = DateTimeOffset.MinValue;
        private int _failureCount;

        public ExponentialBackoff(ISystemClock clock)
        {
            _clock = clock;
        }

        public bool ShouldAttempt()
        {
            lock (_lock)
            {
                return _clock.GetUtcNow() >= _retryAfter;
            }
        }

        public int RecordFailure()
        {
            lock (_lock)
            {
                _failureCount++;
                _retryAfter = _clock.GetUtcNow() + _retryDelay;
                _retryDelay = TimeSpan.FromTicks(Math.Min(_retryDelay.Ticks * 2, MaxRetryDelay.Ticks));
                return _failureCount;
            }
        }

        public void RecordSuccess()
        {
            lock (_lock)
            {
                _failureCount = 0;
                _retryDelay = InitialRetryDelay;
                _retryAfter = DateTimeOffset.MinValue;
            }
        }
    }
}
