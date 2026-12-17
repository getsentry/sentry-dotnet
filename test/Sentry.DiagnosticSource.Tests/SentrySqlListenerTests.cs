using Sentry.Internal.DiagnosticSource;
using static Sentry.Internal.DiagnosticSource.SentrySqlListener;

namespace Sentry.DiagnosticSource.Tests;

public class SentrySqlListenerTests
{
    private static Func<ISpan, bool> GetValidator(string type)
        => type switch
        {
            SqlDataWriteConnectionOpenBeforeCommand or
                SqlMicrosoftWriteConnectionOpenBeforeCommand or
                SqlMicrosoftWriteConnectionOpenAfterCommand or
                SqlDataWriteConnectionOpenAfterCommand or
                SqlMicrosoftWriteConnectionCloseAfterCommand or
                SqlDataWriteConnectionCloseAfterCommand =>
                span => span.Operation == "db.connection",

            SqlDataBeforeExecuteCommand or
                SqlMicrosoftBeforeExecuteCommand or
                SqlDataAfterExecuteCommand or
                SqlMicrosoftAfterExecuteCommand or
                SqlDataWriteCommandError or
                SqlMicrosoftWriteCommandError =>
                span => span.Operation == "db.query",
            _ => throw new NotSupportedException()
        };

    private class ThrowToOperationClass
    {
        // ReSharper disable UnusedMember.Local
        public string OperationId => throw new Exception();

        public string ConnectionId { get; set; }
        // ReSharper restore UnusedMember.Local
    }

    private class Fixture
    {
        private TransactionTracer GetSampledTransaction() => new TransactionTracer(Hub, "foo", "bar");

        private UnsampledTransaction GetUnsampledTransaction() => new UnsampledTransaction(Hub, new TransactionContext("foo", "bar"));

        internal ITransactionTracer Tracer { get; }

        public InMemoryDiagnosticLogger Logger { get; }

        public SentryOptions Options { get; }

        public IReadOnlyCollection<ISpan> Spans => Tracer?.Spans;
        public IHub Hub { get; }

        public Fixture(bool isSampled = true)
        {
            Logger = new InMemoryDiagnosticLogger();

            Options = new SentryOptions
            {
                Debug = true,
                DiagnosticLogger = Logger,
                DiagnosticLevel = SentryLevel.Debug,
                TracesSampleRate = 1
            };

            Hub = Substitute.For<IHub>();
            Tracer = isSampled ? GetSampledTransaction() : GetUnsampledTransaction();

            var scope = new Scope
            {
                Transaction = Tracer
            };

            Hub.When(hub => hub.ConfigureScope(Arg.Any<Action<Scope>>()))
                .Do(callback => callback.Arg<Action<Scope>>().Invoke(scope));
        }
    }

    [Fact]
    public void OnNext_UnknownKey_SpanNotInvoked()
    {
        // Assert
        var fixture = new Fixture();
        var hub = fixture.Hub;
        var interceptor = new SentrySqlListener(hub, new SentryOptions());

        // Act
        interceptor.OnNext(new("Unknown", null));

        // Assert
        hub.DidNotReceive().GetSpan();
    }

    [Theory]
    [InlineData(SqlMicrosoftBeforeExecuteCommand, true)]
    [InlineData(SqlDataBeforeExecuteCommand, true)]
    [InlineData(SqlMicrosoftWriteConnectionOpenBeforeCommand, false)]
    [InlineData(SqlDataWriteConnectionOpenBeforeCommand, false)]
    public void OnNext_KnownKey_GetSpanInvoked(string key, bool addConnectionSpan)
    {
        // Arrange
        var fixture = new Fixture();
        var hub = fixture.Hub;
        var interceptor = new SentrySqlListener(hub, new SentryOptions());
        if (addConnectionSpan)
        {
            fixture.Tracer.StartChild("abc").SetExtra(SqlKeys.DbConnectionId, Guid.Empty);
        }

        // Act
        interceptor.OnNext(
            new(key,
                new
                {
                    OperationId = Guid.NewGuid(),
                    ConnectionId = Guid.NewGuid(),
                    Command = new
                    {
                        CommandText = ""
                    }
                }));

        // Assert
        var spans = fixture.Spans.Where(s => s.Operation != "abc").ToList();
        Assert.NotEmpty(spans);

        Assert.True(GetValidator(key)(spans[0]));
    }

    [Theory]
    [InlineData(SqlMicrosoftWriteConnectionOpenBeforeCommand)]
    [InlineData(SqlDataWriteConnectionOpenBeforeCommand)]
    public void OnNext_KnownButNotSampled_SpanNotCreated(string key)
    {
        // Arrange
        var fixture = new Fixture(false);
        var hub = fixture.Hub;
        var interceptor = new SentrySqlListener(hub, new SentryOptions());

        // Act
        interceptor.OnNext(
            new(key,
                new
                {
                    OperationId = Guid.NewGuid(),
                    ConnectionId = Guid.NewGuid(),
                    Command = new
                    {
                        CommandText = ""
                    }
                }));

        Assert.Empty(fixture.Tracer.Spans);
    }

    [Theory]
    [InlineData(SqlMicrosoftWriteConnectionOpenBeforeCommand, SqlMicrosoftWriteConnectionOpenAfterCommand,
        SqlMicrosoftWriteConnectionCloseAfterCommand, SqlMicrosoftBeforeExecuteCommand,
        SqlMicrosoftAfterExecuteCommand)]
    [InlineData(SqlDataWriteConnectionOpenBeforeCommand, SqlDataWriteConnectionOpenAfterCommand,
        SqlDataWriteConnectionCloseAfterCommand, SqlDataBeforeExecuteCommand, SqlDataAfterExecuteCommand)]
    public void OnNext_HappyPaths_IsValid(string connectionOpenKey, string connectionUpdateKey,
        string connectionCloseKey, string queryStartKey, string queryEndKey)
    {
        // Arrange
        var fixture = new Fixture();
        var hub = fixture.Hub;
        var interceptor = new SentrySqlListener(hub, new SentryOptions());
        var query = "SELECT * FROM ...";
        var connectionId = Guid.NewGuid();
        var connectionOperationId = Guid.NewGuid();
        var connectionOperationIdClosed = Guid.NewGuid();
        var queryOperationId = Guid.NewGuid();
        var dbName = "rentals";
        var dbSource = "127.0.0.1";
        var connection = new { Database = dbName, DataSource = dbSource };
        var command = new { CommandText = query };

        // Act
        interceptor.OnNext(
            new(connectionOpenKey,
                new
                {
                    OperationId = connectionOperationId,
                    Connection = connection
                }));
        interceptor.OnNext(
            new(connectionUpdateKey,
                new
                {
                    OperationId = connectionOperationId,
                    ConnectionId = connectionId,
                    Connection = connection
                }));
        interceptor.OnNext(
            new(queryStartKey,
                new
                {
                    OperationId = queryOperationId,
                    ConnectionId = connectionId,
                    Command = command
                }));
        interceptor.OnNext(
            new(queryEndKey,
                new
                {
                    OperationId = queryOperationId,
                    ConnectionId = connectionId,
                    Command = command
                }));
        interceptor.OnNext(
            new(connectionCloseKey,
                new
                {
                    OperationId = connectionOperationIdClosed,
                    ConnectionId = connectionId,
                    Connection = connection
                }));

        // Assert
        fixture.Spans.Should().HaveCount(2);
        var connectionSpan = fixture.Spans.First(s => GetValidator(connectionOpenKey)(s));
        var commandSpan = fixture.Spans.First(s => GetValidator(queryStartKey)(s));

        // Validate if all spans were finished.
        // ReSharper disable once ParameterOnlyUsedForPreconditionCheck.Local
        Assert.All(fixture.Spans, span =>
        {
            Assert.True(span.IsFinished);
            Assert.Equal(SpanStatus.Ok, span.Status);
        });

        // Check connections between spans.
        Assert.Equal(fixture.Tracer.SpanId, connectionSpan.ParentSpanId);
        Assert.Equal(fixture.Tracer.SpanId, commandSpan.ParentSpanId);

        // Validate descriptions and extra data is set correctly
        Assert.Equal(query, commandSpan.Description);
        Assert.Equal(queryOperationId, commandSpan.Extra.TryGetValue<string, Guid>(SqlKeys.DbOperationId));
        Assert.Equal(connectionId, commandSpan.Extra.TryGetValue<string, Guid>(SqlKeys.DbConnectionId));
        Assert.Equal(dbName, commandSpan.Extra.TryGetValue<string, string>(OTelKeys.DbName));
        Assert.Equal("sql", commandSpan.Extra.TryGetValue<string, string>(OTelKeys.DbSystem));
        ((SpanTracer)commandSpan).Origin.Should().Be(SentrySqlListener.SqlListenerOrigin);

        Assert.Equal(dbName, connectionSpan.Description);
        Assert.Equal(connectionOperationId, connectionSpan.Extra.TryGetValue<string, Guid>(SqlKeys.DbOperationId));
        Assert.Equal(connectionId, connectionSpan.Extra.TryGetValue<string, Guid>(SqlKeys.DbConnectionId));
        Assert.Equal(dbName, connectionSpan.Extra.TryGetValue<string, string>(OTelKeys.DbName));
        Assert.Equal(dbSource, connectionSpan.Extra.TryGetValue<string, string>(OTelKeys.DbServer));
        Assert.Equal("sql", connectionSpan.Extra.TryGetValue<string, string>(OTelKeys.DbSystem));
        ((SpanTracer)connectionSpan).Origin.Should().Be(SentrySqlListener.SqlListenerOrigin);
    }

    [Theory]
    [InlineData(SqlMicrosoftWriteConnectionOpenBeforeCommand, SqlMicrosoftWriteConnectionOpenAfterCommand,
        SqlMicrosoftWriteConnectionCloseAfterCommand, SqlMicrosoftBeforeExecuteCommand,
        SqlMicrosoftAfterExecuteCommand)]
    [InlineData(SqlDataWriteConnectionOpenBeforeCommand, SqlDataWriteConnectionOpenAfterCommand,
        SqlDataWriteConnectionCloseAfterCommand, SqlDataBeforeExecuteCommand, SqlDataAfterExecuteCommand)]
    public void OnNext_HappyPathsInsideChildSpan_IsValid(string connectionOpenKey, string connectionUpdateKey,
        string connectionCloseKey, string queryStartKey, string queryEndKey)
    {
        // Arrange
        var fixture = new Fixture();
        var hub = fixture.Hub;
        var interceptor = new SentrySqlListener(hub, new SentryOptions());
        var query = "SELECT * FROM ...";
        var connectionId = Guid.NewGuid();
        var connectionOperationId = Guid.NewGuid();
        var connectionOperationIdClosed = Guid.NewGuid();
        var queryOperationId = Guid.NewGuid();
        var connection = new object();
        var command = new { CommandText = query };

        // Act
        var childSpan = fixture.Tracer.StartChild("Child Span");
        interceptor.OnNext(
            new(connectionOpenKey,
                new
                {
                    OperationId = connectionOperationId,
                    Connection = connection
                }));
        interceptor.OnNext(
            new(connectionUpdateKey,
                new
                {
                    OperationId = connectionOperationId,
                    ConnectionId = connectionId,
                    Connection = connection
                }));
        interceptor.OnNext(
            new(queryStartKey,
                new
                {
                    OperationId = queryOperationId,
                    ConnectionId = connectionId,
                    Command = command
                }));
        interceptor.OnNext(
            new(queryEndKey,
                new
                {
                    OperationId = queryOperationId,
                    ConnectionId = connectionId,
                    Command = command
                }));
        interceptor.OnNext(
            new(connectionCloseKey,
                new
                {
                    OperationId = connectionOperationIdClosed,
                    ConnectionId = connectionId,
                    Connection = connection
                }));
        childSpan.Finish();

        // Assert
        fixture.Spans.Should().HaveCount(3);
        var connectionSpan = fixture.Spans.First(s => GetValidator(connectionOpenKey)(s));
        var commandSpan = fixture.Spans.First(s => GetValidator(queryStartKey)(s));

        // Validate if all spans were finished.
        // ReSharper disable once ParameterOnlyUsedForPreconditionCheck.Local
        Assert.All(fixture.Spans, span =>
        {
            Assert.True(span.IsFinished);
            Assert.Equal(SpanStatus.Ok, span.Status);
        });

        // Check connections between spans.
        Assert.Equal(childSpan.SpanId, connectionSpan.ParentSpanId);
        Assert.Equal(childSpan.SpanId, commandSpan.ParentSpanId);

        Assert.Equal(query, commandSpan.Description);
    }

    [Theory]
    [InlineData(SqlMicrosoftWriteConnectionOpenBeforeCommand, SqlMicrosoftWriteConnectionOpenAfterCommand,
        SqlMicrosoftWriteConnectionCloseAfterCommand)]
    [InlineData(SqlDataWriteConnectionOpenBeforeCommand, SqlDataWriteConnectionOpenAfterCommand,
        SqlDataWriteConnectionCloseAfterCommand)]
    public void OnNext_TwoConnectionSpansWithSameId_FinishBothWithOk(string connectionBeforeKey,
        string connectionUpdate, string connectionClose)
    {
        // Arrange
        var fixture = new Fixture();
        var hub = fixture.Hub;
        var interceptor = new SentrySqlListener(hub, new SentryOptions());
        var connectionId = Guid.NewGuid();
        var connectionOperationIds = new List<Guid>
        {
            Guid.NewGuid(),
            Guid.NewGuid()
        };

        // Act
        for (var i = 0; i < 2; i++)
        {
            var connection = new object();
            interceptor.OnNext(
                new(connectionBeforeKey,
                    new
                    {
                        OperationId = connectionOperationIds[i],
                        Connection = connection
                    }));
            // Connection Id is set.
            interceptor.OnNext(
                new(connectionUpdate,
                    new
                    {
                        OperationId = connectionOperationIds[i],
                        ConnectionId = connectionId,
                        Connection = connection
                    }));
            interceptor.OnNext(
                new(connectionClose,
                    new
                    {
                        OperationId = connectionOperationIds[i],
                        ConnectionId = connectionId,
                        Connection = connection
                    }));
        }

        // Assert
        fixture.Spans.Should().HaveCount(2);

        // Validate if all spans were finished.
        // ReSharper disable once ParameterOnlyUsedForPreconditionCheck.Local
        Assert.All(fixture.Spans, span =>
        {
            Assert.True(span.IsFinished);
            Assert.Equal(SpanStatus.Ok, span.Status);
            Assert.Equal(connectionId, (Guid)span.Extra[SqlKeys.DbConnectionId]!);
        });
    }

    [Theory]
    [InlineData(SqlMicrosoftWriteConnectionOpenBeforeCommand, SqlMicrosoftWriteConnectionOpenAfterCommand,
        SqlMicrosoftWriteConnectionCloseAfterCommand, SqlMicrosoftBeforeExecuteCommand,
        SqlMicrosoftAfterExecuteCommand)]
    [InlineData(SqlDataWriteConnectionOpenBeforeCommand, SqlDataWriteConnectionOpenAfterCommand,
        SqlDataWriteConnectionCloseAfterCommand, SqlDataBeforeExecuteCommand, SqlDataAfterExecuteCommand)]
    public void OnNext_ExecuteQueryCalledBeforeConnectionId_ExecuteParentIsConnectionSpan(string connectionBeforeKey,
        string connectionUpdate, string connectionClose, string executeBeforeKey, string executeAfterKey)
    {
        // Arrange
        var fixture = new Fixture();
        var hub = fixture.Hub;
        var interceptor = new SentrySqlListener(hub, new SentryOptions());
        var query = "SELECT * FROM ...";
        var connectionId = Guid.NewGuid();
        var connectionOperationId = Guid.NewGuid();
        var queryOperationId = Guid.NewGuid();
        var connection = new object();
        var command = new { CommandText = query };

        // Act
        interceptor.OnNext(
            new(connectionBeforeKey,
                new
                {
                    OperationId = connectionOperationId,
                    Connection = connection
                }));
        // Connection span has no connection ID and query will temporarily have Transaction as parent.
        interceptor.OnNext(
            new(executeBeforeKey,
                new
                {
                    OperationId = queryOperationId,
                    ConnectionId = connectionId,
                    Command = command
                }));
        // Connection Id is set.
        interceptor.OnNext(
            new(connectionUpdate,
                new
                {
                    OperationId = connectionOperationId,
                    ConnectionId = connectionId,
                    Connection = connection
                }));
        // Query sets ParentId to ConnectionId.
        interceptor.OnNext(
            new(executeAfterKey,
                new
                {
                    OperationId = queryOperationId,
                    ConnectionId = connectionId,
                    Command = command
                }));
        interceptor.OnNext(
            new(connectionClose,
                new
                {
                    OperationId = connectionOperationId,
                    ConnectionId = connectionId,
                    Connection = connection
                }));

        // Assert
        fixture.Spans.Should().HaveCount(2);
        var connectionSpan = fixture.Spans.First(s => GetValidator(connectionBeforeKey)(s));
        var commandSpan = fixture.Spans.First(s => GetValidator(executeBeforeKey)(s));

        // Validate if all spans were finished.
        // ReSharper disable once ParameterOnlyUsedForPreconditionCheck.Local
        Assert.All(fixture.Spans, span =>
        {
            Assert.True(span.IsFinished);
            Assert.Equal(SpanStatus.Ok, span.Status);
        });

        // Check connections between spans.
        Assert.Equal(fixture.Tracer.SpanId, connectionSpan.ParentSpanId);
        Assert.Equal(fixture.Tracer.SpanId, commandSpan.ParentSpanId);

        Assert.Equal(query, commandSpan.Description);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(10)]
    [InlineData(11)]
    [InlineData(12)]
    [InlineData(13)]
    [InlineData(14)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(18)]
    [InlineData(19)]
    public async Task OnNext_ParallelExecution_IsValidAsync(int testNumber)
    {
        _ = testNumber;
        // Arrange
        var fixture = new Fixture();
        var hub = fixture.Hub;
        var interceptor = new SentrySqlListener(hub, fixture.Options);
        var maxItems = 8;
        var query = "SELECT * FROM ...";
        var connectionsIds = Enumerable.Range(0, maxItems).Select(_ => Guid.NewGuid()).ToList();
        var connectionOperationsIds = Enumerable.Range(0, maxItems).Select(_ => Guid.NewGuid()).ToList();
        var connectionOperations2Ids = Enumerable.Range(0, maxItems).Select(_ => Guid.NewGuid()).ToList();
        var queryOperationsIds = Enumerable.Range(0, maxItems).Select(_ => Guid.NewGuid()).ToList();
        var queryOperations2Ids = Enumerable.Range(0, maxItems).Select(_ => Guid.NewGuid()).ToList();
        var evt = new ManualResetEvent(false);
        var ready = new ManualResetEvent(false);
        var counter = 0;

        // Act
        var taskList = Enumerable.Range(1, maxItems).Select(_ => Task.Run(() =>
        {
            var threadId = Interlocked.Increment(ref counter) - 1;

            if (threadId == maxItems - 1)
            {
                ready.Set();
            }

            evt.WaitOne();

            // 1 repeated connection with 1 query where the first query will start before connection span gets the connectionId.
            void SimulateDbRequest(List<Guid> connectionOperationIds, List<Guid> queryOperationIds)
            {
                var connection = new object();
                var command = new { CommandText = query };
                interceptor.OpenConnectionStart(connection, connectionOperationIds[threadId]);
                interceptor.ExecuteQueryStart(command, queryOperationIds[threadId], connectionsIds[threadId]);
                interceptor.OpenConnectionStarted(connection, connectionOperationIds[threadId], connectionsIds[threadId]);
                interceptor.ExecuteQueryFinish(command, queryOperationIds[threadId], connectionsIds[threadId]);
                interceptor.OpenConnectionClose(connection, connectionOperationIds[threadId], connectionsIds[threadId]);
            }

            SimulateDbRequest(connectionOperationsIds, queryOperationsIds);
            SimulateDbRequest(connectionOperations2Ids, queryOperations2Ids);

        })).ToList();

        ready.WaitOne();
        evt.Set();
        await Task.WhenAll(taskList);

        // Assert
        // 1 connection span and 1 query span, executed twice for 11 threads.
        fixture.Spans.Should().HaveCount(2 * 2 * maxItems);

        var openSpans = fixture.Spans.Where(span => !span.IsFinished);
        var closedSpans = fixture.Spans.Where(span => span.IsFinished);
        var connectionSpans = fixture.Spans.Where(span => span.Operation is "db.connection").ToList();
        var closedConnectionSpans = connectionSpans.Where(span => span.IsFinished).ToList();
        var querySpans = fixture.Spans.Where(span => span.Operation is "db.query").ToList();

        // We have two connections per thread, despite having the same ConnectionId, both will be closed.
        closedConnectionSpans.Should().HaveCount(2 * maxItems);
        querySpans.Should().HaveCount(2 * maxItems);

        // Open Spans should not have any Connection key.
        Assert.All(openSpans, span => Assert.False(span.Extra.ContainsKey(SqlKeys.DbConnectionId)));
        Assert.All(closedSpans, span => Assert.Equal(SpanStatus.Ok, span.Status));

        // Assert that all connectionIds is set and ParentId set to Trace.
        // ReSharper disable once ParameterOnlyUsedForPreconditionCheck.Local
        Assert.All(closedConnectionSpans, connectionSpan =>
        {
            Assert.NotNull(connectionSpan.Extra[SqlKeys.DbConnectionId]);
            Assert.NotNull(connectionSpan.Extra[SqlKeys.DbOperationId]);
            Assert.Equal(fixture.Tracer.SpanId, connectionSpan.ParentSpanId);
        });

        // Assert all Query spans have the correct ParentId Set and record the Connection Id.
        Assert.All(querySpans, querySpan =>
        {
            Assert.True(querySpan.IsFinished);
            Assert.Equal(fixture.Tracer.SpanId, querySpan.ParentSpanId);

            var queryConnectionId = querySpan.Extra.TryGetValue<string, Guid?>(SqlKeys.DbConnectionId);
            queryConnectionId.Should().NotBeNull();
        });

        fixture.Logger.Entries.Should().BeEmpty();
    }

    [Theory]
    [InlineData(false, "SELECT * FROM [Order Details 2] WHERE [Email] = N'jane@example.com' AND [Id] > 42")]
    [InlineData(true, "SELECT * FROM [Order Details 2] WHERE [Email] = ? AND [Id] > ?")]
    public void OnNext_DataCollection_SanitizesCommandTextOnlyWhenConfigured(bool configureDataCollection, string expectedDescription)
    {
        // Arrange
        var fixture = new Fixture();
        var options = new SentryOptions();
        if (configureDataCollection)
        {
            options.ConfigureDataCollection();
        }
        var listener = new SentrySqlListener(fixture.Hub, options);
        var operationId = Guid.NewGuid();
        var connectionId = Guid.NewGuid();
        var command = new { CommandText = "SELECT * FROM [Order Details 2] WHERE [Email] = N'jane@example.com' AND [Id] > 42" };

        // Act
        listener.OnNext(new(SqlMicrosoftBeforeExecuteCommand, new { OperationId = operationId, ConnectionId = connectionId, Command = command }));
        listener.OnNext(
            new(SqlMicrosoftAfterExecuteCommand,
                new
                {
                    OperationId = operationId,
                    ConnectionId = connectionId,
                    Command = command
                }));

        // Assert
        fixture.Spans.Single().Description.Should().Be(expectedDescription);
    }

    [Fact]
    public void OnNext_HappyPathWithError_TransactionWithErroredCommand()
    {
        // Arrange
        var fixture = new Fixture();
        var hub = fixture.Hub;
        var interceptor = new SentrySqlListener(hub, new SentryOptions());
        var query = "SELECT * FROM ...";
        var connectionId = Guid.NewGuid();
        var connectionOperationId = Guid.NewGuid();
        var connectionOperationIdClosed = Guid.NewGuid();
        var queryOperationId = Guid.NewGuid();
        var connection = new object();
        var command = new { CommandText = query };

        // Act
        interceptor.OnNext(
            new(SqlMicrosoftWriteConnectionOpenBeforeCommand,
                new
                {
                    OperationId = connectionOperationId,
                    Connection = connection
                }));
        interceptor.OnNext(
            new(SqlMicrosoftWriteConnectionOpenAfterCommand,
                new
                {
                    OperationId = connectionOperationId,
                    ConnectionId = connectionId,
                    Connection = connection
                }));
        interceptor.OnNext(
            new(SqlMicrosoftBeforeExecuteCommand,
                new
                {
                    OperationId = queryOperationId,
                    ConnectionId = connectionId,
                    Command = command
                }));
        //Errored Query
        interceptor.OnNext(
            new(SqlMicrosoftWriteCommandError,
                new
                {
                    OperationId = queryOperationId,
                    ConnectionId = connectionId,
                    Command = command
                }));
        interceptor.OnNext(
            new(SqlMicrosoftWriteConnectionCloseAfterCommand,
                new
                {
                    OperationId = connectionOperationIdClosed,
                    ConnectionId = connectionId,
                    Connection = connection
                }));

        // Assert
        fixture.Spans.Should().HaveCount(2);

        var connectionSpan = fixture.Spans.First(s => GetValidator(SqlMicrosoftWriteConnectionOpenBeforeCommand)(s));
        var commandSpan = fixture.Spans.First(s => GetValidator(SqlMicrosoftBeforeExecuteCommand)(s));

        Assert.True(connectionSpan.IsFinished);
        Assert.Equal(SpanStatus.Ok, connectionSpan.Status);

        // Assert the failed command.
        Assert.True(commandSpan.IsFinished);
        Assert.Equal(SpanStatus.InternalError, commandSpan.Status);

        // Check connections between spans.
        Assert.Equal(fixture.Tracer.SpanId, connectionSpan.ParentSpanId);
        Assert.Equal(fixture.Tracer.SpanId, commandSpan.ParentSpanId);

        Assert.Equal(query, commandSpan.Description);
    }

    [Fact]
    public void OnNext_ThrowsException_ExceptionIsolated()
    {
        // Arrange
        var fixture = new Fixture();
        var hub = fixture.Hub;
        var interceptor = new SentrySqlListener(hub, new SentryOptions());
        var exceptionReceived = false;

        // Act
        try
        {
            interceptor.OnNext(
                new(SqlMicrosoftWriteConnectionOpenBeforeCommand,
                    new ThrowToOperationClass()));
        }
        catch (Exception)
        {
            exceptionReceived = true;
        }

        // Assert
        Assert.False(exceptionReceived);
    }

    [Fact]
    public void OnNext_EndEventsOnThreadWithoutScope_FinishesSpans()
    {
        // Arrange
        var options = new SentryOptions
        {
            Dsn = ValidDsn,
            TracesSampleRate = 1,
            Transport = new RecordingTransport(),
            ScopeStackContainer = new ThreadScopeStackContainer()
        };
        using var hub = new Hub(options);
        var transaction = hub.StartTransaction("name", "operation");
        hub.ConfigureScope(scope => scope.Transaction = transaction);
        var listener = new SentrySqlListener(hub, options);
        var connectionOperationId = Guid.NewGuid();
        var queryOperationId = Guid.NewGuid();
        var connectionId = Guid.NewGuid();
        var connection = new { Database = "rentals", DataSource = "127.0.0.1" };
        var command = new { CommandText = "SELECT 1" };

        // Act
        listener.OpenConnectionStart(connection, connectionOperationId);
        OnAnotherThread(() => listener.OpenConnectionStarted(connection, connectionOperationId, connectionId));
        listener.ExecuteQueryStart(command, queryOperationId, connectionId);
        OnAnotherThread(() => listener.ExecuteQueryFinish(command, queryOperationId, connectionId));
        OnAnotherThread(() => listener.OpenConnectionClose(connection, Guid.NewGuid(), connectionId));

        // Assert
        transaction.Spans.Should().HaveCount(2).And.OnlyContain(span => span.IsFinished);
        transaction.Spans.Should().ContainSingle(span => span.Operation == "db.connection" && span.Description == "rentals");
        transaction.Spans.Should().ContainSingle(span => span.Operation == "db.query" && span.Description == "SELECT 1" &&
            span.Extra.TryGetValue<string, string>(OTelKeys.DbName) == "rentals");
    }

    [Fact]
    public void OnNext_ReusedCommandStartsBeforePreviousRunEnds_FinishesEachRunsSpan()
    {
        // Arrange
        var fixture = new Fixture();
        var listener = new SentrySqlListener(fixture.Hub, new SentryOptions());
        var connectionId = Guid.NewGuid();
        var command = new { CommandText = "SELECT 1" };
        var firstRun = Guid.NewGuid();
        var secondRun = Guid.NewGuid();

        // Act
        listener.ExecuteQueryStart(command, firstRun, connectionId);
        listener.ExecuteQueryStart(command, secondRun, connectionId);
        listener.ExecuteQueryFinish(command, firstRun, connectionId);
        listener.ExecuteQueryFinishWithError(command, secondRun, connectionId);

        // Assert
        fixture.Spans.Single(span => span.Extra.TryGetValue<string, Guid>(SqlKeys.DbOperationId) == firstRun)
            .Status.Should().Be(SpanStatus.Ok);
        fixture.Spans.Single(span => span.Extra.TryGetValue<string, Guid>(SqlKeys.DbOperationId) == secondRun)
            .Status.Should().Be(SpanStatus.InternalError);
    }

    [Fact]
    public void OnNext_OpenFailsThenSucceedsOnSameConnection_FinishesBothSpans()
    {
        // Arrange
        var fixture = new Fixture();
        var listener = new SentrySqlListener(fixture.Hub, new SentryOptions());
        var connection = new object();
        var connectionId = Guid.NewGuid();
        var failedOpen = Guid.NewGuid();
        var retriedOpen = Guid.NewGuid();

        // Act
        listener.OpenConnectionStart(connection, failedOpen);
        listener.OpenConnectionFailed(connection, failedOpen);
        listener.OpenConnectionStart(connection, retriedOpen);
        listener.OpenConnectionStarted(connection, retriedOpen, connectionId);
        listener.OpenConnectionClose(connection, Guid.NewGuid(), connectionId);

        // Assert
        fixture.Spans.Single(span => span.Extra.TryGetValue<string, Guid>(SqlKeys.DbOperationId) == failedOpen)
            .Status.Should().Be(SpanStatus.InternalError);
        fixture.Spans.Single(span => span.Extra.TryGetValue<string, Guid>(SqlKeys.DbOperationId) == retriedOpen)
            .Status.Should().Be(SpanStatus.Ok);
    }

    [Fact]
    public void OnNext_ConnectionIdOfUnclosedConnectionReused_ClosesTheClosingConnectionsSpan()
    {
        // Arrange
        var fixture = new Fixture();
        var listener = new SentrySqlListener(fixture.Hub, new SentryOptions());
        var connectionId = Guid.NewGuid();
        var unclosed = new object();
        var unclosedOperationId = Guid.NewGuid();
        var reusing = new object();
        var reusingOperationId = Guid.NewGuid();

        // Act
        listener.OpenConnectionStart(unclosed, unclosedOperationId);
        listener.OpenConnectionStarted(unclosed, unclosedOperationId, connectionId);
        listener.OpenConnectionStart(reusing, reusingOperationId);
        listener.OpenConnectionStarted(reusing, reusingOperationId, connectionId);
        listener.OpenConnectionClose(reusing, Guid.NewGuid(), connectionId);

        // Assert
        fixture.Spans.Single(span => span.Extra.TryGetValue<string, Guid>(SqlKeys.DbOperationId) == reusingOperationId)
            .IsFinished.Should().BeTrue();
        fixture.Spans.Single(span => span.Extra.TryGetValue<string, Guid>(SqlKeys.DbOperationId) == unclosedOperationId)
            .IsFinished.Should().BeFalse();
    }

    [Fact]
    public void OnNext_CommandTextChangesBeforeEndEvent_SpanKeepsTextItRan()
    {
        // Arrange
        var fixture = new Fixture();
        var listener = new SentrySqlListener(fixture.Hub, new SentryOptions());
        var command = new FakeCommand { CommandText = "UPDATE Orders SET Shipped = 1" };
        var operationId = Guid.NewGuid();
        var connectionId = Guid.NewGuid();

        // Act
        listener.ExecuteQueryStart(command, operationId, connectionId);
        var descriptionWhileRunning = fixture.Spans.Single().Description;
        command.CommandText = "DELETE FROM Carts";
        listener.ExecuteQueryFinish(command, operationId, connectionId);

        // Assert
        descriptionWhileRunning.Should().Be("UPDATE Orders SET Shipped = 1");
        fixture.Spans.Single().Description.Should().Be("UPDATE Orders SET Shipped = 1");
    }

    [Theory]
    [InlineData(SqlMicrosoftBeforeExecuteCommand)]
    [InlineData(SqlDataBeforeExecuteCommand)]
    public void OnNext_CommandStartsWithoutSampledTransaction_LogsNoError(string key)
    {
        // Arrange
        var fixture = new Fixture(isSampled: false);
        var listener = new SentrySqlListener(fixture.Hub, fixture.Options);

        // Act
        listener.OnNext(new(key,
            new { OperationId = Guid.NewGuid(), ConnectionId = Guid.NewGuid(), Command = new { CommandText = "SELECT 1" } }));

        // Assert
        fixture.Logger.Entries.Should().NotContain(entry => entry.Level == SentryLevel.Error);
    }

    private static void OnAnotherThread(Action action)
    {
        var thread = new Thread(() => action());
        thread.Start();
        thread.Join();
    }

    private class FakeCommand
    {
        public string CommandText { get; set; }
    }
}
