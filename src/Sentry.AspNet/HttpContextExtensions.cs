using Sentry.AspNet.Internal;
using Sentry.Extensibility;
using Sentry.Internal;
using Sentry.Internal.DataCollection;
using Sentry.Internal.OpenTelemetry;
using Sentry.Protocol;

namespace Sentry.AspNet;

/// <summary>
/// Sentry extensions for <see cref="HttpContext"/>.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class HttpContextExtensions
{
    private const string HttpContextTransactionItemName = "__SentryTransaction";
    internal const string AspNetOrigin = "auto.http.aspnet";

    private static SentryTraceHeader? TryGetSentryTraceHeader(HttpContext context, SentryOptions? options)
    {
        var value = context.Request.Headers.Get(SentryTraceHeader.HttpHeaderName);
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        options?.LogDebug("Received Sentry trace header '{0}'.", value);

        try
        {
            return SentryTraceHeader.Parse(value);
        }
        catch (Exception ex)
        {
            options?.LogError(ex, "Invalid Sentry trace header '{0}'.", value);
            return null;
        }
    }

    private static BaggageHeader? TryGetBaggageHeader(HttpContext context, SentryOptions? options)
    {
        var value = context.Request.Headers.Get(BaggageHeader.HttpHeaderName);
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        // Note: If there are multiple baggage headers, they will be joined with comma delimiters,
        // and can thus be treated as a single baggage header.

        options?.LogDebug("Received baggage header '{0}'.", value);

        try
        {
            return BaggageHeader.TryParse(value, onlySentry: true);
        }
        catch (Exception ex)
        {
            options?.LogError(ex, "Invalid baggage header '{0}'.", value);
            return null;
        }
    }

    /// <summary>
    /// Starts or continues a Sentry trace from the incoming request's "sentry-trace" and "baggage" headers,
    /// without starting a transaction.
    /// </summary>
    /// <remarks>
    /// The trace is stored in the scope's propagation context, so events captured while handling the request
    /// carry the same trace ID and outgoing requests propagate it, even when tracing is disabled.
    /// To also record a transaction for the request, use <see cref="StartSentryTransaction"/> instead.
    /// </remarks>
    public static void StartOrContinueTrace(this HttpContext httpContext)
    {
        var options = SentrySdk.CurrentOptions;

        var traceHeader = TryGetSentryTraceHeader(httpContext, options);
        var baggageHeader = TryGetBaggageHeader(httpContext, options);

        var method = httpContext.Request.HttpMethod;
        var path = httpContext.Request.Path;

        var transactionName = $"{method} {path}";
        const string operation = "http.server";

        SentrySdk.ContinueTrace(traceHeader, baggageHeader, transactionName, operation);
    }

    /// <summary>
    /// Starts a new Sentry transaction that encompasses the currently executing HTTP request.
    /// </summary>
    public static ITransactionTracer StartSentryTransaction(this HttpContext httpContext)
    {
        var method = httpContext.Request.HttpMethod;
        var path = httpContext.Request.Path;
        var options = SentrySdk.CurrentOptions;

        var traceHeader = TryGetSentryTraceHeader(httpContext, options);
        var baggageHeader = TryGetBaggageHeader(httpContext, options);

        var transactionName = $"{method} {path}";
        const string transactionOperation = "http.server";

        var transactionContext = SentrySdk.ContinueTrace(traceHeader, baggageHeader, transactionName, transactionOperation);
        transactionContext.NameSource = TransactionNameSource.Url;

        var customSamplingContext = new Dictionary<string, object?>(3, StringComparer.Ordinal)
        {
            ["__HttpMethod"] = method,
            ["__HttpPath"] = path,
            ["__HttpContext"] = httpContext,
        };

        // Set the Dynamic Sampling Context from the baggage header, if it exists
        var dynamicSamplingContext = baggageHeader?.CreateDynamicSamplingContext();

        if (traceHeader is not null && baggageHeader is null)
        {
            // We received a sentry-trace header without a baggage header, which indicates the request
            // originated from an older SDK that doesn't support dynamic sampling.
            // Set DynamicSamplingContext.Empty to "freeze" the DSC on the transaction.
            // See:
            // https://develop.sentry.dev/sdk/performance/dynamic-sampling-context/#freezing-dynamic-sampling-context
            // https://develop.sentry.dev/sdk/performance/dynamic-sampling-context/#unified-propagation-mechanism
            dynamicSamplingContext = DynamicSamplingContext.Empty();
        }

        var transaction = SentrySdk.StartTransaction(transactionContext, customSamplingContext, dynamicSamplingContext);
        transaction.Contexts.Trace.Origin = AspNetOrigin;

        SentrySdk.ConfigureScope(static (scope, transaction) => scope.Transaction = transaction, transaction);
        httpContext.Items[HttpContextTransactionItemName] = transaction;

        if (options?.DataCollectionResolver.Cookies is { Mode: not KeyValueCollectionMode.Off } cookieBehavior &&
            transaction.IsSampled is true)
        {
            var cookies = httpContext.Request.GetFilteredCookies(cookieBehavior);
            transaction.Request.Cookies = CookieFilter.ToEventCookies(cookies);
            if (cookies.Length > 0)
            {
                transaction.SetData(CookieFilter.RequestCookieAttribute, cookies);
            }
        }

        return transaction;
    }

    /// <summary>
    /// Finishes an active Sentry transaction that encompasses the currently executing HTTP request (if present).
    /// </summary>
    public static void FinishSentryTransaction(this HttpContext httpContext)
    {
        if (!httpContext.Items.Contains(HttpContextTransactionItemName))
        {
            return;
        }

        if (httpContext.Items[HttpContextTransactionItemName] is not ISpan transaction)
        {
            return;
        }

        var statusCode = httpContext.Response.StatusCode;
        transaction.SetData(OtelSemanticConventions.AttributeHttpResponseStatusCode, statusCode);
        var status = SpanStatusConverter.FromHttpStatusCode(statusCode);
        if (httpContext.Error is not { } error)
        {
            transaction.Finish(status);
            return;
        }

        if (status == SpanStatus.Ok)
        {
            status = error is HttpException httpException
                ? SpanStatusConverter.FromHttpStatusCode(httpException.GetHttpCode())
                : SpanStatusConverter.FromException(error);
        }

        transaction.Finish(error, status);
    }
}
