namespace Sentry.Internal;

/// <summary>
/// Resolves the effective policy for each data collection category: from
/// <see cref="SentryOptions.DataCollection"/> when the application configured it, and from the legacy
/// <see cref="SentryOptions.SendDefaultPii"/> otherwise. Integrations read their policy from here rather than
/// from either option.
/// </summary>
/// <remarks>
/// Resolution is per query rather than a snapshot, because <see cref="SentryOptions"/> stays mutable after
/// <c>Init</c>.
/// </remarks>
internal sealed class DataCollectionResolver(SentryOptions options)
{
    private static readonly KeyValueCollectionBehavior DenyList = KeyValueCollectionBehavior.DenyList();
    private static readonly KeyValueCollectionBehavior Off = KeyValueCollectionBehavior.Off;

    private DataCollectionOptions? Configured => options.DataCollection;

#pragma warning disable CS0618
    private bool SendDefaultPii => options.SendDefaultPii;
#pragma warning restore CS0618

    public bool UserInfo => Configured?.UserInfo ?? SendDefaultPii;

    public bool GraphQLDocument => Configured?.GraphQL.Document ?? SendDefaultPii;

    public bool GraphQLVariables => Configured?.GraphQL.Variables ?? SendDefaultPii;

    public bool GenAIInputs => Configured?.GenAI.Inputs ?? true;

    public bool GenAIOutputs => Configured?.GenAI.Outputs ?? true;

    public bool SanitizeDbStatements => Configured is not null;

    public KeyValueCollectionBehavior Cookies =>
        Configured?.Cookies ?? (SendDefaultPii ? DenyList : Off);

    public KeyValueCollectionBehavior RequestHeaders => Configured?.HttpHeaders.Request ?? DenyList;

    public KeyValueCollectionBehavior ResponseHeaders => Configured?.HttpHeaders.Response ?? DenyList;

    /// <summary>
    /// Temporary bridge for call sites that only sent headers with <c>SendDefaultPii</c>; remove with it, see
    /// https://github.com/getsentry/sentry-dotnet/issues/5439
    /// </summary>
    public KeyValueCollectionBehavior RequestHeadersWithLegacyPiiGate =>
        Configured?.HttpHeaders.Request ?? (SendDefaultPii ? DenyList : Off);

    /// <summary>
    /// Temporary bridge for call sites that only sent headers with <c>SendDefaultPii</c>; remove with it, see
    /// https://github.com/getsentry/sentry-dotnet/issues/5439
    /// </summary>
    public KeyValueCollectionBehavior ResponseHeadersWithLegacyPiiGate =>
        Configured?.HttpHeaders.Response ?? (SendDefaultPii ? DenyList : Off);

    public KeyValueCollectionBehavior UrlQueryParams => Configured?.UrlQueryParams ?? DenyList;

    /// <summary>
    /// Temporary bridge for call sites that only sent the URL fragment with <c>SendDefaultPii</c>; remove with it, see
    /// https://github.com/getsentry/sentry-dotnet/issues/5439
    /// </summary>
    public KeyValueCollectionBehavior UrlFragmentWithLegacyPiiGate =>
        Configured?.UrlQueryParams ?? (SendDefaultPii ? DenyList : Off);

    /// <summary>
    /// Temporary bridge for redacting URL credentials in breadcrumbs and span descriptions without
    /// <c>SendDefaultPii</c>; remove with it, see https://github.com/getsentry/sentry-dotnet/issues/5439
    /// </summary>
    public bool RedactUrlCredentialsWithLegacyPiiGate => Configured is null && !SendDefaultPii;

    public bool HostName => !options.IsDeviceOnly && (Configured?.HostName ?? true);

    /// <summary>
    /// Temporary bridge for call sites that only sent the machine name with <c>SendDefaultPii</c>; remove with it, see
    /// https://github.com/getsentry/sentry-dotnet/issues/5439
    /// </summary>
    public bool HostNameWithLegacyPiiGate => !options.IsDeviceOnly && (Configured?.HostName ?? SendDefaultPii);

    public bool IncomingRequestBody => CollectsBody(HttpBodyTypes.IncomingRequest, legacyFallback: true);

    public bool OutgoingRequestBody => CollectsBody(HttpBodyTypes.OutgoingRequest, SendDefaultPii);

    public bool IncomingResponseBody => CollectsBody(HttpBodyTypes.IncomingResponse, SendDefaultPii);

    public bool OutgoingResponseBody => CollectsBody(HttpBodyTypes.OutgoingResponse, SendDefaultPii);

    private bool CollectsBody(HttpBodyTypes bodyType, bool legacyFallback) => Configured is { } configured
        ? (configured.HttpBodies & bodyType) == bodyType
        : legacyFallback;
}
