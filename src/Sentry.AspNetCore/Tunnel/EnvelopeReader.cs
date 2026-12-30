using System.IO.Pipelines;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Http;
using Sentry.Extensibility;

namespace Sentry.AspNetCore.Tunnel;

/// <summary>
/// Reads the envelope in a request body. A read can time out or fail without Kestrel logging an error, which the SDK
/// would capture as an event, as long as the request is aborted after a <see cref="ConnectionResetException"/>.
/// </summary>
internal sealed class EnvelopeReader(PipeReader body, SentryOptions? options) : PipeReader
{
    private const int MaxHeaderLineBytes = 64 * 1024;

    private ReadOnlySequence<byte> _headerLine;

    /// <summary>
    /// Returns the envelope header line, which the next read returns again. It's empty if it's too long.
    /// </summary>
    public async Task<byte[]> PeekHeaderLineAsync()
    {
        while (true)
        {
            var result = await ReadAsync(CancellationToken.None).ConfigureAwait(false);
            var buffer = result.Buffer;
            if (buffer.PositionOf((byte)'\n') is { } newline)
            {
                buffer = buffer.Slice(0, newline);
            }
            else if (!result.IsCompleted && buffer.Length <= MaxHeaderLineBytes)
            {
                AdvanceTo(buffer.Start, buffer.End);
                continue;
            }

            byte[] headerLine = buffer.Length <= MaxHeaderLineBytes ? buffer.ToArray() : [];
            AdvanceTo(buffer.End);
            _headerLine = new ReadOnlySequence<byte>(headerLine);
            return headerLine;
        }
    }

    /// <summary>
    /// Reads the envelope. Any I/O error becomes a <see cref="ConnectionResetException"/>, because servers report a
    /// client that is gone in different ways.
    /// </summary>
    public override async ValueTask<ReadResult> ReadAsync(CancellationToken cancellationToken = default)
    {
        if (!_headerLine.IsEmpty)
        {
            return new ReadResult(_headerLine, isCanceled: false, isCompleted: false);
        }

        // Kestrel logs an error if the token cancels a read, see https://github.com/dotnet/aspnetcore/issues/71037
        using var registration = cancellationToken.Register(CancelPendingRead);
        ReadResult result;
        try
        {
            result = await body.ReadAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e) when (e is (IOException or SocketException or OperationCanceledException) and not BadHttpRequestException)
        {
            throw new ConnectionResetException(e.Message, e);
        }

        // Kestrel also cancels a read when the app stops, but the rest of the body still arrives.
        if (result.IsCanceled && cancellationToken.IsCancellationRequested)
        {
            body.AdvanceTo(result.Buffer.Start);
            throw new OperationCanceledException(cancellationToken);
        }

        return result;
    }

    public override void AdvanceTo(SequencePosition consumed) => AdvanceTo(consumed, consumed);

    public override void AdvanceTo(SequencePosition consumed, SequencePosition examined)
    {
        if (_headerLine.IsEmpty)
        {
            body.AdvanceTo(consumed, examined);
        }
        else
        {
            _headerLine = _headerLine.Slice(consumed);
        }
    }

    public override void CancelPendingRead()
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

    public override void Complete(Exception? exception = null)
    {
        // The server completes the body.
    }

    public override bool TryRead(out ReadResult result) => throw new NotSupportedException();
}
