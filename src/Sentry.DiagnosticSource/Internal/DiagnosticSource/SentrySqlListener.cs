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

    internal const string SqlMicrosoftWriteConnectionOpenErrorCommand = "Microsoft.Data.SqlClient.WriteConnectionOpenError";
    internal const string SqlDataWriteConnectionOpenErrorCommand = "System.Data.SqlClient.WriteConnectionOpenError";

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
    private readonly ConditionalWeakTable<object, StrongBox<ISpan?>> _connectionSpans = new();
    private readonly ConditionalWeakTable<object, StrongBox<ISpan?>> _commandSpans = new();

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

    private static Guid? TryGetOperationId(ISpan span) => span.Extra.TryGetValue<string, Guid?>(SqlKeys.DbOperationId);

    private static Guid? TryGetConnectionId(ISpan span) => span.Extra.TryGetValue<string, Guid?>(SqlKeys.DbConnectionId);

    private ISpan? AddSpan(string operation, object? value, ConditionalWeakTable<object, StrongBox<ISpan?>> spans, string owner)
    {
        var transaction = _hub.GetTransactionIfSampled();
        if (transaction == null)
        {
            return null;
        }

        var parent = transaction.GetDbParentSpan();
        var span = parent.StartChild(operation);
        span.SetOrigin(SqlListenerOrigin);
        span.SetExtra(OTelKeys.DbSystem, "sql");
        SetOperationId(span, value?.GetGuidProperty("OperationId", _options.DiagnosticLogger));
        SetConnectionId(span, value?.GetGuidProperty("ConnectionId", _options.DiagnosticLogger));

        if (value?.GetProperty(owner, _options.DiagnosticLogger) is { } key)
        {
            spans.GetValue(key, _ => new StrongBox<ISpan?>()).Value = span;
        }

        return span;
    }

    private void StartCommandSpan(object? value)
    {
        if (AddSpan("db.query", value, _commandSpans, "Command") is not { } commandSpan)
        {
            return;
        }

        // Before 7.0, SqlClient can raise the end event after the caller has moved on, maybe to another CommandText
        var commandText = value?.GetStringProperty("Command.CommandText", _options.DiagnosticLogger);
        commandSpan.Description = _options.DataCollectionResolver.SanitizeDbStatements
            ? SqlSanitizer.Sanitize(commandText, "mssql")
            : commandText;
    }

    private static ISpan? TryGetConnectionSpan(ITransactionTracer transaction, Guid? connectionId) =>
        connectionId == null
            ? null
            : transaction.Spans
                .FirstOrDefault(span =>
                    span is { IsFinished: false, Operation: "db.connection" } &&
                    TryGetConnectionId(span) == connectionId);

    private static ISpan? GetSpan(ConditionalWeakTable<object, StrongBox<ISpan?>> spans, object? key) =>
        key != null && spans.TryGetValue(key, out var box) ? box.Value : null;

    private static ISpan? TakeSpan(ConditionalWeakTable<object, StrongBox<ISpan?>> spans, object? key) =>
        key != null && spans.TryGetValue(key, out var box) ? Interlocked.Exchange(ref box.Value, null) : null;

    private static ISpan? TakeCommandSpan(ConditionalWeakTable<object, StrongBox<ISpan?>> spans, object? command, Guid? operationId)
    {
        if (operationId == null || command == null || !spans.TryGetValue(command, out var box) || box.Value is not { } latest)
        {
            return null;
        }

        if (TryGetOperationId(latest) == operationId)
        {
            Interlocked.CompareExchange(ref box.Value, null, latest);
            return latest;
        }

        // Before 7.0, SqlClient can start a reused command again before it ends the previous run
        return latest.GetTransaction().Spans
            .FirstOrDefault(span => !span.IsFinished && TryGetOperationId(span) == operationId);
    }

    private void UpdateConnectionSpan(object? value)
    {
        if (value == null)
        {
            return;
        }

        var operationId = value.GetGuidProperty("OperationId", _options.DiagnosticLogger);
        if (GetSpan(_connectionSpans, value.GetProperty("Connection", _options.DiagnosticLogger)) is { } connectionSpan &&
            TryGetOperationId(connectionSpan) == operationId)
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


        var operationId = value.GetGuidProperty("OperationId", _options.DiagnosticLogger);
        if (TakeCommandSpan(_commandSpans, value.GetProperty("Command", _options.DiagnosticLogger), operationId) is not { } commandSpan)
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

        commandSpan.Finish(spanStatus);
    }

    private void FinishConnectionSpan(object? value, SpanStatus spanStatus)
    {
        if (TakeSpan(_connectionSpans, value?.GetProperty("Connection", _options.DiagnosticLogger)) is not { } connectionSpan)
        {
            return;
        }

        TrySetConnectionStatistics(connectionSpan, value);
        connectionSpan.Finish(spanStatus);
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
                    StartCommandSpan(kvp.Value);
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
                case SqlMicrosoftWriteConnectionOpenErrorCommand or SqlDataWriteConnectionOpenErrorCommand:
                    FinishConnectionSpan(kvp.Value, SpanStatus.InternalError);
                    return;
                case SqlMicrosoftWriteConnectionCloseAfterCommand or SqlDataWriteConnectionCloseAfterCommand:
                    FinishConnectionSpan(kvp.Value, SpanStatus.Ok);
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
