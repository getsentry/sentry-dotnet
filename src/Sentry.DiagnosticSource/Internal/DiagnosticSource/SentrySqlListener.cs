using System.Runtime.CompilerServices;
using Sentry.Extensibility;
using Sentry.Internal.DataCollection;
using Sentry.Internal.Extensions;

namespace Sentry.Internal.DiagnosticSource;

internal class SentrySqlListener : IObserver<KeyValuePair<string, object?>>
{
    internal const string SqlListenerOrigin = "auto.db.sql_listener";

    internal const string SqlDataWriteConnectionOpenBeforeCommand = "System.Data.SqlClient.WriteConnectionOpenBefore";
    internal const string SqlMicrosoftWriteConnectionOpenBeforeCommand = "Microsoft.Data.SqlClient.WriteConnectionOpenBefore";

    internal const string SqlMicrosoftWriteConnectionOpenAfterCommand = "Microsoft.Data.SqlClient.WriteConnectionOpenAfter";
    internal const string SqlDataWriteConnectionOpenAfterCommand = "System.Data.SqlClient.WriteConnectionOpenAfter";

    internal const string SqlMicrosoftWriteConnectionCloseAfterCommand = "Microsoft.Data.SqlClient.WriteConnectionCloseAfter";
    internal const string SqlDataWriteConnectionCloseAfterCommand = "System.Data.SqlClient.WriteConnectionCloseAfter";

    internal const string SqlDataBeforeExecuteCommand = "System.Data.SqlClient.WriteCommandBefore";
    internal const string SqlMicrosoftBeforeExecuteCommand = "Microsoft.Data.SqlClient.WriteCommandBefore";

    internal const string SqlDataAfterExecuteCommand = "System.Data.SqlClient.WriteCommandAfter";
    internal const string SqlMicrosoftAfterExecuteCommand = "Microsoft.Data.SqlClient.WriteCommandAfter";

    internal const string SqlDataWriteCommandError = "System.Data.SqlClient.WriteCommandError";
    internal const string SqlMicrosoftWriteCommandError = "Microsoft.Data.SqlClient.WriteCommandError";

    private readonly IHub _hub;
    private readonly SentryOptions _options;

    // SqlClient can end an operation on a thread that can't see the scope, so spans are kept with its own objects
    private readonly ConditionalWeakTable<object, ISpan> _connectionSpans = new();
    private readonly ConditionalWeakTable<object, ISpan> _commandSpans = new();

    public SentrySqlListener(IHub hub, SentryOptions options)
    {
        _hub = hub;
        _options = options;
    }

    private static void SetDatabaseName(ISpan span, string databaseName)
    {
        Debug.Assert(databaseName != string.Empty);

        span.SetExtra(OTelKeys.DbName, databaseName);
    }

    private static void SetDatabaseAddress(ISpan span, string databaseAddress)
    {
        Debug.Assert(databaseAddress != string.Empty);

        span.SetExtra(OTelKeys.DbServer, databaseAddress);
    }

    private static void SetConnectionId(ISpan span, Guid? connectionId)
    {
        Debug.Assert(connectionId != Guid.Empty);

        span.SetExtra(SqlKeys.DbConnectionId, connectionId);
    }

    private static void SetOperationId(ISpan span, Guid? operationId)
    {
        Debug.Assert(operationId != Guid.Empty);

        span.SetExtra(SqlKeys.DbOperationId, operationId);
    }

    private static Guid? TryGetConnectionId(ISpan span) => span.Extra.TryGetValue<string, Guid?>(SqlKeys.DbConnectionId);

    private void AddSpan(string operation, object? value, ConditionalWeakTable<object, ISpan> spans, string owner)
    {
        var transaction = _hub.GetTransactionIfSampled();
        if (transaction == null)
        {
            return;
        }

        var parent = transaction.GetDbParentSpan();
        var span = parent.StartChild(operation);
        span.SetOrigin(SqlListenerOrigin);
        span.SetExtra(OTelKeys.DbSystem, "sql");
        SetOperationId(span, value?.GetGuidProperty("OperationId", _options.DiagnosticLogger));
        SetConnectionId(span, value?.GetGuidProperty("ConnectionId", _options.DiagnosticLogger));

        if (value?.GetProperty(owner, _options.DiagnosticLogger) is { } key)
        {
            spans.Remove(key);
            spans.Add(key, span);
        }
    }

    private static ISpan? TryGetConnectionSpan(ITransactionTracer transaction, Guid? connectionId) =>
        connectionId == null
            ? null
            : transaction.Spans
                .FirstOrDefault(span =>
                    span is { IsFinished: false, Operation: "db.connection" } &&
                    TryGetConnectionId(span) == connectionId);

    private static ISpan? TakeSpan(ConditionalWeakTable<object, ISpan> spans, object? key)
    {
        if (key == null || !spans.TryGetValue(key, out var span))
        {
            return null;
        }

        spans.Remove(key);
        return span;
    }

    private void UpdateConnectionSpan(object? value)
    {
        if (value == null)
        {
            return;
        }

        if (value.GetProperty("Connection", _options.DiagnosticLogger) is { } connection &&
            _connectionSpans.TryGetValue(connection, out var connectionSpan))
        {
            if (value.GetGuidProperty("ConnectionId", _options.DiagnosticLogger) is { } connectionId)
            {
                SetConnectionId(connectionSpan, connectionId);
            }

            if (value.GetStringProperty("Connection.Database", _options.DiagnosticLogger) is { } dbName)
            {
                connectionSpan.Description = dbName;
                SetDatabaseName(connectionSpan, dbName);
            }

            if (value.GetStringProperty("Connection.DataSource", _options.DiagnosticLogger) is { } dbSource)
            {
                SetDatabaseAddress(connectionSpan, dbSource);
            }
        }
    }

    private void FinishCommandSpan(object? value, SpanStatus spanStatus)
    {
        if (value == null)
        {
            return;
        }


        if (TakeSpan(_commandSpans, value.GetProperty("Command", _options.DiagnosticLogger)) is not { } commandSpan)
        {
            return;
        }

        // Try to lookup the associated connection span so that we can store the db.name in
        // the command span as well. This will be easier for users to read/identify than the
        // ConnectionId (which is a Guid)
        var connectionId = value.GetGuidProperty("ConnectionId", _options.DiagnosticLogger);
        if (TryGetConnectionSpan(commandSpan.GetTransaction(), connectionId) is { } connectionSpan)
        {
            if (connectionSpan.Extra.TryGetValue<string, string>(OTelKeys.DbName) is { } dbName)
            {
                SetDatabaseName(commandSpan, dbName);
            }
        }

        var commandText = value.GetStringProperty("Command.CommandText", _options.DiagnosticLogger);
        commandSpan.Description = _options.DataCollectionResolver.SanitizeDbStatements
            ? SqlSanitizer.Sanitize(commandText, "mssql")
            : commandText;
        commandSpan.Finish(spanStatus);
    }

    public void OnCompleted() { }

    public void OnError(Exception error) { }

    public void OnNext(KeyValuePair<string, object?> kvp)
    {
        try
        {
            switch (kvp.Key)
            {
                // Query
                case SqlMicrosoftBeforeExecuteCommand or SqlDataBeforeExecuteCommand:
                    AddSpan("db.query", kvp.Value, _commandSpans, "Command");
                    return;
                case SqlMicrosoftAfterExecuteCommand or SqlDataAfterExecuteCommand:
                    FinishCommandSpan(kvp.Value, SpanStatus.Ok);
                    return;
                case SqlMicrosoftWriteCommandError or SqlDataWriteCommandError:
                    FinishCommandSpan(kvp.Value, SpanStatus.InternalError);
                    return;

                // Connection
                case SqlMicrosoftWriteConnectionOpenBeforeCommand or SqlDataWriteConnectionOpenBeforeCommand:
                    AddSpan("db.connection", kvp.Value, _connectionSpans, "Connection");
                    return;
                case SqlMicrosoftWriteConnectionOpenAfterCommand or SqlDataWriteConnectionOpenAfterCommand:
                    UpdateConnectionSpan(kvp.Value);
                    return;
                case SqlMicrosoftWriteConnectionCloseAfterCommand or SqlDataWriteConnectionCloseAfterCommand
                    when TakeSpan(_connectionSpans, kvp.Value?.GetProperty("Connection", _options.DiagnosticLogger)) is { } closeSpan:
                    TrySetConnectionStatistics(closeSpan, kvp.Value);
                    closeSpan.Finish(SpanStatus.Ok);
                    return;
            }
        }
        catch (Exception ex)
        {
            _options.LogError(ex, "Failed to intercept SQL event.");
        }
    }

    private void TrySetConnectionStatistics(ISpan span, object? value)
    {
        if (value?.GetProperty("Statistics", _options.DiagnosticLogger) is not Dictionary<object, object> statistics)
        {
            return;
        }

        if (statistics["SelectRows"] is long selectRows)
        {
            span.SetExtra("rows_sent", selectRows);
        }

        if (statistics["BytesReceived"] is long bytesReceived)
        {
            span.SetExtra("bytes_received", bytesReceived);
        }

        if (statistics["BytesSent"] is long bytesSent)
        {
            span.SetExtra("bytes_sent ", bytesSent);
        }
    }
}
