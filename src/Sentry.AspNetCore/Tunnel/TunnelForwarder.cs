using System.IO.Pipelines;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using Sentry.Extensibility;

namespace Sentry.AspNetCore.Tunnel;

/// <summary>
/// Forwards an envelope posted by a browser SDK to Sentry, following tunnelForward.ts in sentry-javascript.
/// </summary>
internal static class TunnelForwarder
{
    private const int MaxEnvelopeHeaderBytes = 64 * 1024;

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
                context.Response.StatusCode = StatusCodes.Status502BadGateway;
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

        var (headerDsn, error) = await ReadEnvelopeDsnAsync(request.BodyReader, context.RequestAborted)
            .ConfigureAwait(false);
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
        forward.Content = new StreamContent(request.BodyReader.AsStream(leaveOpen: true));
        forward.Content.Headers.ContentType = new MediaTypeHeaderValue("application/x-sentry-envelope");
        AddClientHeaders(context, forward);

        if (bufferBody)
        {
            try
            {
                await forward.Content.LoadIntoBufferAsync().ConfigureAwait(false);
            }
            catch (HttpRequestException)
            {
                await RejectAsync(response, StatusCodes.Status400BadRequest, "Invalid envelope").ConfigureAwait(false);
                return;
            }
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

    /// <summary>
    /// Reads the DSN from the envelope header line, leaving everything read in the body for the forward.
    /// </summary>
    private static async Task<(string? Dsn, string? Error)> ReadEnvelopeDsnAsync(
        PipeReader reader,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            ReadResult result;
            try
            {
                result = await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or OperationCanceledException)
            {
                return (null, "Invalid envelope");
            }

            var buffer = result.Buffer;
            var newline = buffer.PositionOf((byte)'\n');
            if (newline is null && !result.IsCompleted && buffer.Length <= MaxEnvelopeHeaderBytes)
            {
                reader.AdvanceTo(buffer.Start, buffer.End);
                continue;
            }

            var headerLine = newline is { } end ? buffer.Slice(0, end) : buffer;
            var header = headerLine.Length <= MaxEnvelopeHeaderBytes
                ? ReadDsn(headerLine)
                : (null, "Invalid envelope");
            reader.AdvanceTo(buffer.Start, buffer.End);
            return header;
        }
    }

    private static (string? Dsn, string? Error) ReadDsn(ReadOnlySequence<byte> headerLine)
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
        catch (JsonException)
        {
            return (null, "Invalid envelope");
        }
    }

    private static void AddClientHeaders(HttpContext context, HttpRequestMessage forward)
    {
        var requestHeaders = context.Request.Headers;
        foreach (var name in ClientHeaders)
        {
            var value = requestHeaders[name];
            if (!StringValues.IsNullOrEmpty(value))
            {
                forward.Headers.TryAddWithoutValidation(name, value.ToString());
            }
        }

        var remoteIp = context.Connection.RemoteIpAddress?.ToString();
        var forwardedFor = requestHeaders["X-Forwarded-For"].ToString();
        var appendedForwardedFor = string.Join(", ", new[] { forwardedFor, remoteIp }.Where(ip => !string.IsNullOrEmpty(ip)));
        if (appendedForwardedFor.Length > 0)
        {
            forward.Headers.TryAddWithoutValidation("X-Forwarded-For", appendedForwardedFor);
        }

        // The precedence Relay uses. Sentry SaaS replaces this header with the connecting IP but keeps the ones above.
        string?[] clientIps =
        [
            requestHeaders["CF-Connecting-IP"],
            requestHeaders["X-Vercel-Forwarded-For"],
            forwardedFor,
            remoteIp,
        ];
        if (clientIps.FirstOrDefault(ip => !string.IsNullOrEmpty(ip)) is { } clientIp)
        {
            forward.Headers.TryAddWithoutValidation("X-Sentry-Forwarded-For", clientIp);
        }
    }

    private static Task RejectAsync(HttpResponse response, int statusCode, string message)
    {
        response.StatusCode = statusCode;
        return response.WriteAsync(message);
    }
}
