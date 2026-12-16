namespace Sentry.EntityFramework.Tests;

[Collection("Sequential")]
public class SentryQueryPerformanceListenerTests
{
    internal const string DbReaderKey = SentryQueryPerformanceListener.DbReaderKey;
    internal const string DbNonQueryKey = SentryQueryPerformanceListener.DbNonQueryKey;
    internal const string DbScalarKey = SentryQueryPerformanceListener.DbScalarKey;

    private class Fixture
    {
        public DbConnection DbConnection { get; }
        public TestDbContext DbContext { get; }
        public IHub Hub { get; }
        public ITransactionTracer Tracer { get; }

        public ConcurrentBag<ISpan> Spans = new();

        public Fixture()
        {
            DbConnection = Effort.DbConnectionFactory.CreateTransient();
            DbContext = new TestDbContext(DbConnection, true);
            Hub = Substitute.For<IHub>();
            Tracer = Substitute.For<ITransactionTracer>();
            Tracer.StartChild(Arg.Any<string>()).ReturnsForAnyArgs(AddSpan);
            Hub.GetSpan().ReturnsForAnyArgs(Tracer);
        }

        private ISpan AddSpan(CallInfo callInfo)
        {
            var span = Substitute.For<ISpan>();
            span.Operation = callInfo.Arg<string>();
            Spans.Add(span);
            return span;
        }

        public SentryQueryPerformanceListener GetListener()
            => new(Hub, new SentryOptions());
    }

    private readonly Fixture _fixture = new();
    private readonly IDiagnosticLogger _logger;

    public SentryQueryPerformanceListenerTests(ITestOutputHelper output)
    {
        _logger = Substitute.ForPartsOf<TestOutputDiagnosticLogger>(output, SentryLevel.Debug);
    }

    [Theory]
    [InlineData(DbScalarKey)]
    [InlineData(DbNonQueryKey)]
    [InlineData(DbReaderKey)]
    public void interceptorInvoked_WithException_StartsSpan(string expectedOperation)
    {
        // Arrange
        var expected = new
        {
            Query = "Expected query string"
        };

        var interceptor = _fixture.GetListener();

        var command = new EffortCommand
        {
            CommandText = expected.Query
        };

        // Act
        switch (expectedOperation)
        {
            case DbScalarKey:
                interceptor.ScalarExecuting(command, new DbCommandInterceptionContext<object> { Exception = new() });
                break;
            case DbNonQueryKey:
                interceptor.NonQueryExecuting(command, new DbCommandInterceptionContext<int> { Exception = new() });
                break;
            case DbReaderKey:
                interceptor.ReaderExecuting(command, new DbCommandInterceptionContext<DbDataReader> { Exception = new() });
                break;
            default:
                throw new NotImplementedException();
        }

        // Assert
        var span = _fixture.Spans.First();
        Assert.Equal(expected.Query, span.Description);
        Assert.Equal(expectedOperation, span.Operation);
        span.Received(0).Finish(Arg.Any<SpanStatus>());
    }

    [Theory]
    [InlineData(DbScalarKey)]
    [InlineData(DbNonQueryKey)]
    [InlineData(DbReaderKey)]
    public void InterceptorInvokeExecuted_WithException_CloseSpanWithError(string expectedOperation)
    {
        // Arrange
        var expected = new
        {
            Query = "Expected query string"
        };

        var interceptor = _fixture.GetListener();

        var command = new EffortCommand
        {
            CommandText = expected.Query
        };

        // Act
        switch (expectedOperation)
        {
            case DbScalarKey:
                {
                    var context = new DbCommandInterceptionContext<object> { Exception = new() };
                    interceptor.ScalarExecuting(command, context);
                    interceptor.ScalarExecuted(command, context);
                }
                break;
            case DbNonQueryKey:
                {
                    var context = new DbCommandInterceptionContext<int> { Exception = new() };
                    interceptor.NonQueryExecuting(command, context);
                    interceptor.NonQueryExecuted(command, context);
                }
                break;
            case DbReaderKey:
                {
                    var context = new DbCommandInterceptionContext<DbDataReader> { Exception = new() };
                    interceptor.ReaderExecuting(command, context);
                    interceptor.ReaderExecuted(command, context);
                }
                break;
            default:
                throw new NotImplementedException();
        }

        // Assert
        var span = _fixture.Spans.First();
        Assert.Equal(expected.Query, span.Description);
        Assert.Equal(expectedOperation, span.Operation);
        span.Received(1).Finish(Arg.Any<Exception>());
    }

    [Theory]
    [InlineData(DbScalarKey)]
    [InlineData(DbNonQueryKey)]
    [InlineData(DbReaderKey)]
    public void InterceptorInvokeExecuted_WithoutException_CloseSpanWithOk(string expectedOperation)
    {
        // Arrange
        var expected = new
        {
            Query = "Expected query string"
        };

        var interceptor = _fixture.GetListener();

        var command = new EffortCommand
        {
            CommandText = expected.Query
        };

        // Act
        switch (expectedOperation)
        {
            case DbScalarKey:
                {
                    var context = new DbCommandInterceptionContext<object>();
                    interceptor.ScalarExecuting(command, context);
                    interceptor.ScalarExecuted(command, context);
                }
                break;
            case DbNonQueryKey:
                {
                    var context = new DbCommandInterceptionContext<int>();
                    interceptor.NonQueryExecuting(command, context);
                    interceptor.NonQueryExecuted(command, context);
                }
                break;
            case DbReaderKey:
                {
                    var context = new DbCommandInterceptionContext<DbDataReader>();
                    interceptor.ReaderExecuting(command, context);
                    interceptor.ReaderExecuted(command, context);
                }
                break;
            default:
                throw new NotImplementedException();
        }

        // Assert
        var span = _fixture.Spans.First();
        Assert.Equal(expected.Query, span.Description);
        Assert.Equal(expectedOperation, span.Operation);
        span.Received(1).Finish(Arg.Is<SpanStatus>(status => status == SpanStatus.Ok));
    }

    [Theory]
    [InlineData(false, "SELECT * FROM Users WHERE Email = 'jane@example.com'")]
    [InlineData(true, "SELECT * FROM Users WHERE Email = ?")]
    public void ReaderExecuting_DataCollection_SanitizesOnlyWhenConfigured(bool configureDataCollection, string expectedDescription)
    {
        var options = new SentryOptions();
        if (configureDataCollection)
        {
            options.ConfigureDataCollection();
        }
        var listener = new SentryQueryPerformanceListener(_fixture.Hub, options);
        var command = new EffortCommand { CommandText = "SELECT * FROM Users WHERE Email = 'jane@example.com'" };

        listener.ReaderExecuting(command, new DbCommandInterceptionContext<DbDataReader>());

        _fixture.Spans.Single().Description.Should().Be(expectedDescription);
    }

    [Fact]
    public void ReaderExecuting_MySqlCommand_UsesMySqlQuoting()
    {
        var options = new SentryOptions();
        options.ConfigureDataCollection();
        var listener = new SentryQueryPerformanceListener(_fixture.Hub, options);
        var command = new MySql.Data.MySqlClient.FakeMySqlCommand { CommandText = "SELECT * FROM Users WHERE Name = 'O\\'Brien'" };

        listener.ReaderExecuting(command, new DbCommandInterceptionContext<DbDataReader>());

        _fixture.Spans.Single().Description.Should().Be("SELECT * FROM Users WHERE Name = ?");
    }

    [Fact]
    public void FirstOrDefault_FromDatabase_CapturesQuery()
    {
        // Arrange
        var integration = new DbInterceptionIntegration();
        integration.Register(_fixture.Hub, new SentryOptions { TracesSampleRate = 1 });

        // Act
        _ = _fixture.DbContext.TestTable.FirstOrDefault();

        // Assert
        // This operation will result in one reading operation and two non scalar operations.
        _fixture.Hub.Received(3).GetSpan();
        // In-memory database doesn't have a CommandText so Description is expected to be null
        Assert.Contains(_fixture.Spans,
            span => DbNonQueryKey == span.Operation &&
                    span.Description is
                        "CREATE SCHEMA (CodeFirstDatabase(dbo.__MigrationHistory(ContextKey(Effort.string)MigrationId(Effort.string)Model(Effort.binary)ProductVersion(Effort.string))))");
        Assert.Contains(_fixture.Spans, span => DbNonQueryKey == span.Operation && span.Description is null);
        Assert.Contains(_fixture.Spans, span => DbReaderKey == span.Operation && span.Description is null);

        Assert.All(_fixture.Spans, span => span.Received(1).Finish(Arg.Is<SpanStatus>(status => SpanStatus.Ok == status)));
        integration.Unregister();
    }

    [Fact]
    public void Finish_NoActiveTransaction_LoggerNotCalled()
    {
        // Arrange
        var hub = _fixture.Hub;
        hub.GetSpan().ReturnsNull();

        var options = new SentryOptions
        {
            Debug = true,
            DiagnosticLogger = _logger
        };

        var listener = new SentryQueryPerformanceListener(hub, options);

        // Act
        listener.ScalarExecuted(Substitute.For<DbCommand>(), Substitute.For<DbCommandInterceptionContext<object>>());

        // Assert
        _logger.DidNotReceiveWithAnyArgs().Log(default, default!);
    }

    [Fact]
    public void Finish_NoSpanOnContext_LogsDebug()
    {
        var options = new SentryOptions
        {
            Debug = true,
            DiagnosticLogger = _logger
        };
        var listener = new SentryQueryPerformanceListener(_fixture.Hub, options);

        listener.ReaderExecuted(new EffortCommand(), new DbCommandInterceptionContext<DbDataReader>());

        _logger.Received(1).Log(SentryLevel.Debug, Arg.Is<string>(message => message.Contains("was not found")), Arg.Any<Exception>(), Arg.Any<object[]>());
    }

    [Fact]
    public void ReaderExecuting_NoActiveSpan_StartsNoSpan()
    {
        _fixture.Hub.GetSpan().ReturnsNull();
        var context = new DbCommandInterceptionContext<DbDataReader>();

        _fixture.GetListener().ReaderExecuting(new EffortCommand { CommandText = "SELECT 1" }, context);

        _fixture.Spans.Should().BeEmpty();
        context.GetSpanFromContext().Should().BeNull();
    }

    [Theory]
    [InlineData(DbScalarKey)]
    [InlineData(DbNonQueryKey)]
    [InlineData(DbReaderKey)]
    public void Executing_SqlClientListenerSubscribed_LeavesMicrosoftSqlClientCommandToIt(string operation)
    {
        var listener = new SentryQueryPerformanceListener(_fixture.Hub, new SentryOptions { SqlClientListenerSubscribed = true });
        var command = new Microsoft.Data.SqlClient.FakeSqlCommand();

        switch (operation)
        {
            case DbScalarKey:
                listener.ScalarExecuting(command, new DbCommandInterceptionContext<object>());
                break;
            case DbNonQueryKey:
                listener.NonQueryExecuting(command, new DbCommandInterceptionContext<int>());
                break;
            case DbReaderKey:
                listener.ReaderExecuting(command, new DbCommandInterceptionContext<DbDataReader>());
                break;
            default:
                throw new NotImplementedException();
        }

        _fixture.Spans.Should().BeEmpty();
    }

    [Fact]
    public void ReaderExecuting_SqlClientListenerNotSubscribed_StartsSpanForMicrosoftSqlClientCommand()
    {
        _fixture.GetListener().ReaderExecuting(new Microsoft.Data.SqlClient.FakeSqlCommand(), new DbCommandInterceptionContext<DbDataReader>());

        _fixture.Spans.Should().ContainSingle();
    }

    [Fact]
    public void ReaderExecuting_SqlClientListenerSubscribed_StartsSpanForOtherProviders()
    {
        var listener = new SentryQueryPerformanceListener(_fixture.Hub, new SentryOptions { SqlClientListenerSubscribed = true });

        listener.ReaderExecuting(new MySql.Data.MySqlClient.FakeMySqlCommand(), new DbCommandInterceptionContext<DbDataReader>());

        _fixture.Spans.Should().ContainSingle();
    }

    [Fact]
    public void ReaderExecuting_SqlClientListenerSubscribed_StartsSpanForSystemDataSqlClientOnlyOnNetFramework()
    {
        var listener = new SentryQueryPerformanceListener(_fixture.Hub, new SentryOptions { SqlClientListenerSubscribed = true });

        listener.ReaderExecuting(new System.Data.SqlClient.FakeSqlCommand(), new DbCommandInterceptionContext<DbDataReader>());

#if NETFRAMEWORK
        _fixture.Spans.Should().ContainSingle();
#else
        _fixture.Spans.Should().BeEmpty();
#endif
    }

    [Fact]
    public void ReaderExecuted_CommandLeftToSqlClientListener_LoggerNotCalled()
    {
        var options = new SentryOptions
        {
            Debug = true,
            DiagnosticLogger = _logger,
            SqlClientListenerSubscribed = true
        };
        var listener = new SentryQueryPerformanceListener(_fixture.Hub, options);
        var command = new Microsoft.Data.SqlClient.FakeSqlCommand();
        var context = new DbCommandInterceptionContext<DbDataReader>();

        listener.ReaderExecuting(command, context);
        listener.ReaderExecuted(command, context);

        _logger.DidNotReceiveWithAnyArgs().Log(default, default!);
    }
}
