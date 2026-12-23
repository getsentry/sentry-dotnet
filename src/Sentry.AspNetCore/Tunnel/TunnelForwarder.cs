using System.IO.Pipelines;
using Microsoft.AspNetCore.Connections;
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
        catch (Exception e) when (IsCausedBy<ConnectionResetException>(e))
        {
            options?.LogDebug("Sentry tunnel: the client went away while uploading an envelope.");
            // Kestrel may not have noticed yet, and logs an error if it goes on to read the rest of the body.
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

        var headerLine = await ReadHeaderLineAsync(request.BodyReader).ConfigureAwait(false);
        var (headerDsn, error) = ReadDsn(headerLine);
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
        forward.Content = new EnvelopeContent(headerLine, request.BodyReader, options);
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

    /// <summary>
    /// Takes the envelope header line off the body. The line is empty if it's too long.
    /// </summary>
    private static async Task<byte[]> ReadHeaderLineAsync(PipeReader body)
    {
        while (true)
        {
            var result = await body.ReadAsync(CancellationToken.None).ConfigureAwait(false);
            var buffer = result.Buffer;
            if (buffer.PositionOf((byte)'\n') is { } newline)
            {
                buffer = buffer.Slice(0, newline);
            }
            else if (!result.IsCompleted && buffer.Length <= MaxEnvelopeHeaderBytes)
            {
                body.AdvanceTo(buffer.Start, buffer.End);
                continue;
            }

            byte[] headerLine = buffer.Length <= MaxEnvelopeHeaderBytes ? buffer.ToArray() : [];
            body.AdvanceTo(buffer.End);
            return headerLine;
        }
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

    private static bool IsCausedBy<T>(Exception? e) where T : Exception =>
        e is T || (e is not null && IsCausedBy<T>(e.InnerException));

    private static Task RejectAsync(HttpResponse response, int statusCode, string message)
    {
        response.StatusCode = statusCode;
        return response.WriteAsync(message);
    }

    private sealed class EnvelopeContent(byte[] headerLine, PipeReader body, SentryOptions? options)
        : StreamContent(body.AsStream(leaveOpen: true))
    {
        protected override async Task SerializeToStreamAsync(
            Stream stream,
            TransportContext? context,
            CancellationToken cancellationToken)
        {
            // Kestrel logs an error if the token cancels a read, see https://github.com/dotnet/aspnetcore/issues/71037
            using var registration = cancellationToken.Register(CancelPendingRead);
            await stream.WriteAsync(headerLine, cancellationToken).ConfigureAwait(false);
            await base.SerializeToStreamAsync(stream, context, CancellationToken.None).ConfigureAwait(false);
        }

        // StreamContent's own versions would leave out the header line.
        protected override Stream CreateContentReadStream(CancellationToken cancellationToken) =>
            CreateContentReadStreamAsync().GetAwaiter().GetResult();

        protected override async Task<Stream> CreateContentReadStreamAsync()
        {
            var envelope = new MemoryStream();
            await CopyToAsync(envelope).ConfigureAwait(false);
            envelope.Position = 0;
            return envelope;
        }

        private void CancelPendingRead()
        {
            try
            {
                body.CancelPendingRead();
            }
            catch (Exception e)
            {
                // Kestrel throws once the client has left. Uncaught in a timeout's callback, that ends the process.
                options?.LogDebug("Sentry tunnel: failed to stop reading the request body: {0}", e.Message);
            }
        }
    }
}
