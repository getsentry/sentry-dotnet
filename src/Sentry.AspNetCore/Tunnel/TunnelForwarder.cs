using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Http;
using Sentry.Extensibility;

namespace Sentry.AspNetCore.Tunnel;

/// <summary>
/// Forwards an envelope posted by a browser SDK to Sentry, following tunnelForward.ts in sentry-javascript.
/// </summary>
internal static class TunnelForwarder
{
    // Relay reads these from the browser's own request. Without Origin or Referer it skips the allowed domains check.
    private static readonly string[] ClientHeaders =
    [
        "User-Agent",
        "Sec-CH-UA",
        "Sec-CH-UA-Model",
        "Sec-CH-UA-Platform",
        "Sec-CH-UA-Platform-Version",
        "Origin",
        "Referer",
        "CF-Connecting-IP",
        "X-Vercel-Forwarded-For",
    ];

    private static readonly string[] ForwardedResponseHeaders = ["Retry-After", "X-Sentry-Rate-Limits"];

    /// <summary>
    /// Answers the request. <paramref name="resolveTarget"/> maps the DSN in the envelope header to the DSN to forward
    /// the envelope to, or to null to reject it. The body is streamed to Sentry, unless <paramref name="bufferBody"/>
    /// is set.
    /// </summary>
    public static async Task ForwardAsync(
        HttpContext context,
        HttpClient client,
        Func<TunnelDsn, TunnelDsn?> resolveTarget,
        SentryOptions? options,
        bool bufferBody = false)
    {
        try
        {
            await ForwardEnvelopeAsync(context, client, resolveTarget, options, bufferBody).ConfigureAwait(false);
        }
        catch (Exception e) when (IsCausedBy<ConnectionResetException>(e))
        {
            options?.LogDebug("Sentry tunnel: aborting a request, since its envelope could not be read: {0}", e.GetBaseException().Message);
            // Kestrel may not know yet that the client is gone, and logs an error if it reads the rest of the body.
            context.Abort();
        }
        catch (Exception e)
        {
            if (context.RequestAborted.IsCancellationRequested)
            {
                options?.LogDebug("Sentry tunnel: the client went away while forwarding an envelope.");
                return;
            }

            options?.LogError(e, "Sentry tunnel: failed to forward an envelope to Sentry.");
            if (!context.Response.HasStarted)
            {
                context.Response.StatusCode = IsCausedBy<BadHttpRequestException>(e)
                    ? StatusCodes.Status400BadRequest
                    : StatusCodes.Status502BadGateway;
            }
        }
    }

    private static async Task ForwardEnvelopeAsync(
        HttpContext context,
        HttpClient client,
        Func<TunnelDsn, TunnelDsn?> resolveTarget,
        SentryOptions? options,
        bool bufferBody)
    {
        var request = context.Request;
        var response = context.Response;

        var envelope = new EnvelopeReader(request.BodyReader, options);
        var (headerDsn, error) = ReadDsn(await envelope.PeekHeaderLineAsync().ConfigureAwait(false));
        if (error is not null)
        {
            await RejectAsync(response, StatusCodes.Status400BadRequest, error).ConfigureAwait(false);
            return;
        }

        if (TunnelDsn.TryParse(headerDsn) is not { } dsn || resolveTarget(dsn) is not { } target)
        {
            options?.LogWarning("Sentry tunnel: rejected an envelope for a DSN that is not allowed: {0}", headerDsn);
            await RejectAsync(response, StatusCodes.Status403Forbidden, "DSN not allowed").ConfigureAwait(false);
            return;
        }

        using var forward = new HttpRequestMessage(HttpMethod.Post, target.EnvelopeEndpoint);
        forward.Content = new StreamContent(envelope.AsStream());
        forward.Content.Headers.ContentType = new MediaTypeHeaderValue("application/x-sentry-envelope");
        AddClientHeaders(context, forward);

        if (bufferBody)
        {
            await forward.Content.LoadIntoBufferAsync().ConfigureAwait(false);
        }
        else
        {
            // Not set when buffering, since .NET 8 allocates a buffer of whatever length the sender claims.
            forward.Content.Headers.ContentLength = request.ContentLength;
        }

        // Not linked to the browser's request: once the envelope is here, it goes to Sentry even if the browser leaves.
        using var sentryResponse = await client.SendAsync(forward, CancellationToken.None).ConfigureAwait(false);

        response.StatusCode = (int)sentryResponse.StatusCode;
        if (sentryResponse.Content.Headers.ContentType is { } contentType)
        {
            response.ContentType = contentType.ToString();
        }

        foreach (var name in ForwardedResponseHeaders)
        {
            if (sentryResponse.Headers.TryGetValues(name, out var values))
            {
                response.Headers[name] = values.ToArray();
            }
        }

        await sentryResponse.Content.CopyToAsync(response.Body, context.RequestAborted).ConfigureAwait(false);
    }

    private static (string? Dsn, string? Error) ReadDsn(byte[] headerLine)
    {
        try
        {
            using var header = JsonDocument.Parse(headerLine);
            return header.RootElement switch
            {
                { ValueKind: JsonValueKind.Null } => (null, "Invalid envelope: missing header"),
                { ValueKind: JsonValueKind.Object } root
                    when root.TryGetProperty("dsn", out var dsn) && dsn.ValueKind == JsonValueKind.String
                    => (dsn.GetString(), null),
                _ => (null, "Invalid envelope: missing DSN"),
            };
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            // GetString throws an InvalidOperationException for text that isn't valid Unicode.
            return (null, "Invalid envelope");
        }
    }

    private static void AddClientHeaders(HttpContext context, HttpRequestMessage forward)
    {
        var requestHeaders = context.Request.Headers;
        foreach (var name in ClientHeaders)
        {
            Add(name, requestHeaders[name]);
        }

        var remoteIp = context.Connection.RemoteIpAddress?.ToString();
        var forwardedFor = requestHeaders["X-Forwarded-For"].ToString();
        Add("X-Forwarded-For", string.Join(", ", new[] { forwardedFor, remoteIp }.Where(ip => !string.IsNullOrEmpty(ip))));

        // The precedence Relay uses. Sentry SaaS replaces this header with the connecting IP but keeps the ones above.
        string?[] clientIps =
        [
            requestHeaders["CF-Connecting-IP"],
            requestHeaders["X-Vercel-Forwarded-For"],
            forwardedFor,
            remoteIp,
        ];
        Add("X-Sentry-Forwarded-For", clientIps.FirstOrDefault(ip => !string.IsNullOrEmpty(ip)));

        void Add(string name, string? value)
        {
            // HttpClient doesn't send a request that has any other characters in a header.
            if (!string.IsNullOrEmpty(value) && Ascii.IsValid(value))
            {
                forward.Headers.TryAddWithoutValidation(name, value);
            }
        }
    }

    private static bool IsCausedBy<T>(Exception? e) where T : Exception =>
        e is T || (e is not null && IsCausedBy<T>(e.InnerException));

    private static Task RejectAsync(HttpResponse response, int statusCode, string message)
    {
        response.StatusCode = statusCode;
        return response.WriteAsync(message);
    }
}
