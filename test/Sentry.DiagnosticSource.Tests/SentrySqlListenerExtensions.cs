using Sentry.Internal.DiagnosticSource;

namespace Sentry.DiagnosticSource.Tests;

internal static class SentrySqlListenerExtensions
{
    public static void OpenConnectionStart(this SentrySqlListener listener, object connection, Guid operationId)
        => listener.OnNext(new KeyValuePair<string, object>(
            SentrySqlListener.SqlMicrosoftWriteConnectionOpenBeforeCommand,
            new { OperationId = operationId, Connection = connection }));

    public static void OpenConnectionStarted(this SentrySqlListener listener, object connection, Guid operationId, Guid connectionId)
        => listener.OnNext(new KeyValuePair<string, object>(
            SentrySqlListener.SqlMicrosoftWriteConnectionOpenAfterCommand,
            new { OperationId = operationId, ConnectionId = connectionId, Connection = connection }));

    public static void OpenConnectionFailed(this SentrySqlListener listener, object connection, Guid operationId)
        => listener.OnNext(new KeyValuePair<string, object>(
            SentrySqlListener.SqlMicrosoftWriteConnectionOpenErrorCommand,
            new { OperationId = operationId, Connection = connection }));

    public static void OpenConnectionClose(this SentrySqlListener listener, object connection, Guid operationId, Guid connectionId)
        => listener.OnNext(new KeyValuePair<string, object>(
            SentrySqlListener.SqlMicrosoftWriteConnectionCloseAfterCommand,
            new { OperationId = operationId, ConnectionId = connectionId, Connection = connection }));

    public static void ExecuteQueryStart(this SentrySqlListener listener, object command, Guid operationId, Guid connectionId)
        => listener.OnNext(new KeyValuePair<string, object>(
            SentrySqlListener.SqlDataBeforeExecuteCommand,
            new { OperationId = operationId, ConnectionId = connectionId, Command = command }));

    public static void ExecuteQueryFinish(this SentrySqlListener listener, object command, Guid operationId, Guid connectionId)
        => listener.OnNext(new KeyValuePair<string, object>(
            SentrySqlListener.SqlDataAfterExecuteCommand,
            new { OperationId = operationId, ConnectionId = connectionId, Command = command }));

    public static void ExecuteQueryFinishWithError(this SentrySqlListener listener, object command, Guid operationId, Guid connectionId)
        => listener.OnNext(new KeyValuePair<string, object>(
            SentrySqlListener.SqlDataWriteCommandError,
            new { OperationId = operationId, ConnectionId = connectionId, Command = command }));
}
