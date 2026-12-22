using Sentry.Infrastructure;

namespace Sentry.AspNetCore;

/// <summary>
/// Options for the managed tunnel, which forwards the envelopes of a browser SDK configured with <c>tunnel: true</c>
/// to Sentry, so that ad blockers don't drop them.
/// </summary>
/// <remarks>
/// The browser posts its envelopes to a same-origin path derived from its DSN, such as <c>/fdv680</c>. The tunnel
/// answers a POST to that path before the request reaches the rest of the app. It needs version 11.10.0 or later of the
/// Sentry JavaScript SDK.
/// <para>
/// The tunnel reaches Sentry through <see cref="SentryOptions.HttpProxy"/> and
/// <see cref="SentryOptions.CreateHttpMessageHandler"/>, like the SDK's own transport.
/// </para>
/// <para>
/// This API is experimental and may change in a minor release.
/// </para>
/// </remarks>
/// <seealso href="https://docs.sentry.io/platforms/javascript/troubleshooting/#dealing-with-ad-blockers"/>
[Experimental(DiagnosticId.ExperimentalFeature)]
public class SentryTunnelOptions
{
    /// <summary>
    /// Whether to serve the managed tunnel. Defaults to <see langword="false"/>.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// The DSNs whose envelopes the tunnel forwards, in addition to the server's own DSN. Add the DSN of the browser
    /// SDK here when it reports to a different Sentry project than the server.
    /// </summary>
    /// <remarks>
    /// The tunnel answers one path per DSN. When rotating a DSN, keep the old one here until no browser uses it.
    /// </remarks>
    public IList<string> AllowedDsns { get; set; } = new List<string>();

    /// <summary>
    /// The path prefix that the app is served under, such as <c>/app</c>, when the app adds it with
    /// <c>UsePathBase</c>. Set the same <c>basePath</c> in the browser SDK's tunnel options.
    /// </summary>
    /// <remarks>
    /// Not needed for a prefix that the server strips before the app sees the request, such as an IIS application.
    /// </remarks>
    public string? BasePath { get; set; }
}
