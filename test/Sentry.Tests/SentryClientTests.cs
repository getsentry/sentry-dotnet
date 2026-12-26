#pragma warning disable CS0618

using Sentry.Internal.Http;
using BackgroundWorker = Sentry.Internal.BackgroundWorker;

namespace Sentry.Tests;

public partial class SentryClientTests : IDisposable
{
    private class Fixture : IDisposable
    {
        public SentryOptions SentryOptions { get; set; } = new()
        {
            Dsn = ValidDsn,
            AttachStacktrace = false,
            AutoSessionTracking = false,
            CacheDirectoryPath = null
        };

        public IBackgroundWorker BackgroundWorker { get; set; } = Substitute.For<IBackgroundWorker, IDisposable>();
        public IClientReportRecorder ClientReportRecorder { get; } = Substitute.For<IClientReportRecorder>();
        public RandomValuesFactory RandomValuesFactory { get; set; } = null;
        public ISessionManager SessionManager { get; set; } = Substitute.For<ISessionManager>();
        public BackpressureMonitor BackpressureMonitor { get; set; }

        public Fixture()
        {
            SentryOptions.ClientReportRecorder = ClientReportRecorder;
            BackgroundWorker.EnqueueEnvelope(Arg.Any<Envelope>()).Returns(true);
        }

        public SentryClient GetSut()
        {
            var randomValuesFactory = RandomValuesFactory ?? new IsolatedRandomValuesFactory();
            return new SentryClient(SentryOptions, BackgroundWorker, randomValuesFactory, SessionManager, BackpressureMonitor);
        }

        public void Dispose()
        {
            BackpressureMonitor?.Dispose();
        }
    }

    public void Dispose()
    {
        _fixture.Dispose();
    }

    private readonly Fixture _fixture = new();
    private readonly ITestOutputHelper _output;

    public SentryClientTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void Ctor_DebugTrue_CreatesConsoleDiagnosticLogger()
    {
        // Arrange
        _fixture.SentryOptions.Debug = true;
        _fixture.SentryOptions.DiagnosticLogger = null;

        // Act
        _ = _fixture.GetSut();

        // Assert
        Assert.NotNull(_fixture.SentryOptions.DiagnosticLogger);
        Assert.IsType<ConsoleDiagnosticLogger>(_fixture.SentryOptions.DiagnosticLogger);
    }

    [Fact]
    public void Ctor_DebugFalseButLoggerSet_SetsLoggerToNull()
    {
        // Arrange
        _fixture.SentryOptions.Debug = false;
        _fixture.SentryOptions.DiagnosticLogger = Substitute.For<IDiagnosticLogger>();

        // Act
        _ = _fixture.GetSut();

        // Assert
        Assert.Null(_fixture.SentryOptions.DiagnosticLogger);
    }

    [Fact]
    public void Ctor_DebugTrueAndLoggerSet_KeepsExistingLogger()
    {
        // Arrange
        var existingLogger = Substitute.For<IDiagnosticLogger>();
        _fixture.SentryOptions.Debug = true;
        _fixture.SentryOptions.DiagnosticLogger = existingLogger;

        // Act
        _ = _fixture.GetSut();

        // Assert
        Assert.Same(existingLogger, _fixture.SentryOptions.DiagnosticLogger);
    }

    [Theory]
    [MemberData(nameof(GetExceptionFilterTestCases))]
    public void CaptureEvent_ExceptionFilteredForType(bool shouldFilter, Exception exception, params IExceptionFilter[] filters)
    {
        foreach (var filter in filters)
        {
            _fixture.SentryOptions.AddExceptionFilter(filter);
        }

        var sut = _fixture.GetSut();
        var result = sut.CaptureException(exception);

        Assert.Equal(shouldFilter, result == default);
        _fixture.BackgroundWorker.Received(result == default ? 0 : 1).EnqueueEnvelope(Arg.Any<Envelope>());
    }

    public static IEnumerable<object[]> GetExceptionFilterTestCases()
    {
        var systemExceptionFilter = new ExceptionTypeFilter<SystemException>();
        var applicationExceptionFilter = new ExceptionTypeFilter<ApplicationException>();
        var aggregateExceptionFilter = new ExceptionTypeFilter<AggregateException>();

        // Filtered out for it's the exact filtered type
        yield return new object[]
        {
            true,
            new SystemException(),
            systemExceptionFilter
        };

        // Filtered for it's a derived type
        yield return new object[]
        {
            true,
            new ArithmeticException(),
            systemExceptionFilter
        };

        // Not filtered since it's not in the inheritance chain
        yield return new object[]
        {
            false,
            new Exception(),
            systemExceptionFilter
        };

        // Filtered because it's the only exception under an aggregate exception
        yield return new object[]
        {
            true,
            new AggregateException(new SystemException()),
            systemExceptionFilter
        };

        // Filtered because all exceptions under the aggregate exception are the filtered or derived type
        yield return new object[]
        {
            true,
            new AggregateException(new SystemException(), new ArithmeticException()),
            systemExceptionFilter
        };

        // Filtered because all exceptions under the aggregate exception are covered by all of the filters
        yield return new object[]
        {
            true,
            new AggregateException(new SystemException(), new ApplicationException()),
            systemExceptionFilter,
            applicationExceptionFilter
        };

        // Not filtered because there's an exception under the aggregate not covered by the filters
        yield return new object[]
        {
            false,
            new AggregateException(new SystemException(), new Exception()),
            systemExceptionFilter
        };

        // Filtered because we're specifically filtering out aggregate exceptions (strange, but should work)
        yield return new object[]
        {
            true,
            new AggregateException(),
            aggregateExceptionFilter
        };
    }

    [Fact]
    public void CaptureEvent_IdReturnedToString_NoDashes()
    {
        var sut = _fixture.GetSut();

        var evt = new SentryEvent(new Exception());

        var actual = sut.CaptureEvent(evt);

        var hasDashes = actual.ToString().Contains('-');
        Assert.False(hasDashes);
    }

    [Fact]
    public void CaptureEvent_ExceptionProcessorsOnOptions_Invoked()
    {
        var exceptionProcessor = Substitute.For<ISentryEventExceptionProcessor>();
        _fixture.SentryOptions.AddExceptionProcessorProvider(() => new[] { exceptionProcessor });
        var sut = _fixture.GetSut();

        var evt = new SentryEvent(new Exception());

        _ = sut.CaptureEvent(evt);

        exceptionProcessor.Received(1).Process(evt.Exception!, evt);
    }

    [Fact]
    public void CaptureEvent_ExceptionProcessorsOnScope_Invoked()
    {
        var exceptionProcessor = Substitute.For<ISentryEventExceptionProcessor>();
        var scope = new Scope();
        scope.AddExceptionProcessor(exceptionProcessor);

        var sut = _fixture.GetSut();

        var evt = new SentryEvent(new Exception());

        _ = sut.CaptureEvent(evt, scope);

        exceptionProcessor.Received(1).Process(evt.Exception!, evt);
    }

    [Fact]
    public void CaptureEvent_ExceptionProcessorThrows_DropsEventAndRecordsDiscard()
    {
        var exception = new InvalidOperationException("processor failed");
        var processor = Substitute.For<ISentryEventExceptionProcessor>();
        processor.When(p => p.Process(Arg.Any<Exception>(), Arg.Any<SentryEvent>())).Throw(exception);
        _fixture.SentryOptions.AddExceptionProcessor(processor);
        _fixture.SentryOptions.AddDiagnosticLoggerSubstitute();

        var id = _fixture.GetSut().CaptureEvent(new SentryEvent(new Exception()));

        id.Should().Be(SentryId.Empty);
        _ = _fixture.BackgroundWorker.DidNotReceive().EnqueueEnvelope(Arg.Any<Envelope>());
        _fixture.ClientReportRecorder.Received(1)
            .RecordDiscardedEvent(DiscardReason.CallbackError, DataCategory.Error);
        _fixture.SentryOptions.ReceivedLogError(exception, "Exception processor {0} threw an exception. The event will be dropped.");
    }

    [Fact]
    public void CaptureEvent_SdkExceptionProcessorThrows_SendsEventWithoutDiscard()
    {
        var exception = new InvalidOperationException("processor failed");
        var sdkProcessor = Substitute.For<ISentryEventExceptionProcessor, ISdkProcessor>();
        sdkProcessor.When(p => p.Process(Arg.Any<Exception>(), Arg.Any<SentryEvent>())).Throw(exception);
        var nextProcessor = Substitute.For<ISentryEventExceptionProcessor>();
        _fixture.SentryOptions.AddExceptionProcessor(sdkProcessor);
        _fixture.SentryOptions.AddExceptionProcessor(nextProcessor);
        _fixture.SentryOptions.AddDiagnosticLoggerSubstitute();
        var evt = new SentryEvent(new Exception());

        var id = _fixture.GetSut().CaptureEvent(evt);

        id.Should().Be(evt.EventId);
        nextProcessor.Received(1).Process(evt.Exception!, evt);
        _ = _fixture.BackgroundWorker.Received(1).EnqueueEnvelope(Arg.Any<Envelope>());
        _fixture.ClientReportRecorder.DidNotReceive()
            .RecordDiscardedEvent(Arg.Any<DiscardReason>(), Arg.Any<DataCategory>(), Arg.Any<int>());
        _fixture.SentryOptions.ReceivedLogError(exception, "Exception processor {0} threw an exception. Continuing with the remaining processors.");
    }

    [Fact]
    public void CaptureEvent_NullEventWithScope_EmptyGuid()
    {
        var sut = _fixture.GetSut();
        Assert.Equal(default, sut.CaptureEvent(null, new Scope(_fixture.SentryOptions)));
    }

    [Fact]
    public void CaptureEvent_NullEvent_EmptyGuid()
    {
        var sut = _fixture.GetSut();
        Assert.Equal(default, sut.CaptureEvent(null));
    }

    [Fact]
    public void CaptureEvent_NullScope_QueuesEvent()
    {
        var expectedId = Guid.NewGuid();
        var expectedEvent = new SentryEvent(eventId: expectedId);

        var sut = _fixture.GetSut();

        var actualId = sut.CaptureEvent(expectedEvent);
        Assert.Equal(expectedId, (Guid)actualId);
    }

    [Fact]
    public void CaptureEvent_EventAndScope_QueuesEvent()
    {
        var expectedId = Guid.NewGuid();
        var expectedEvent = new SentryEvent(eventId: expectedId);

        var sut = _fixture.GetSut();

        var actualId = sut.CaptureEvent(expectedEvent, new Scope(_fixture.SentryOptions));
        Assert.Equal(expectedId, (Guid)actualId);
    }

    [Fact]
    public void CaptureEvent_EventAndScope_EvaluatesScope()
    {
        var scope = new Scope(_fixture.SentryOptions);
        var sut = _fixture.GetSut();

        var evaluated = false;
        object actualSender = null;
        object actualScope = null;
        scope.OnEvaluating += (sender, activeScope) =>
        {
            actualSender = sender;
            actualScope = activeScope;
            evaluated = true;
        };

        _ = sut.CaptureEvent(new SentryEvent(), scope);

        Assert.True(evaluated);
        Assert.Same(scope, actualSender);
        Assert.Same(scope, actualScope);
    }

    [Fact]
    public void CaptureEvent_EventAndScope_CopyScopeIntoEvent()
    {
        const string expectedBreadcrumb = "test";
        var scope = new Scope(_fixture.SentryOptions);
        scope.AddBreadcrumb(expectedBreadcrumb);
        var @event = new SentryEvent();

        var sut = _fixture.GetSut();
        _ = sut.CaptureEvent(@event, scope);

        Assert.Equal(scope.Breadcrumbs, @event.Breadcrumbs);
    }

    [SkippableFact]
    public void CaptureEvent_UserIsNull_SetsFallbackUserId()
    {
#if NET5_0_OR_GREATER
        Skip.If(System.OperatingSystem.IsAndroid() || System.OperatingSystem.IsIOS(),
            $"On mobile, User.Id is set by {nameof(GlobalRootScopeIntegration)} at startup, not the enricher.");
#endif
        // Arrange
        // In global mode the userid gets set at app startup via the GlobalRootScopeIntegration, rather than by an
        // enricher during capture... so this functionality in SentryClient only works when IsGlobalModeEnabled is false
        _fixture.SentryOptions.IsGlobalModeEnabled = false;
        var scope = new Scope(_fixture.SentryOptions);
        var @event = new SentryEvent();

        var sut = _fixture.GetSut();

        // Act
        _ = sut.CaptureEvent(@event, scope);

        // Assert
        @event.User.Id.Should().NotBeNullOrWhiteSpace();
    }

    [Theory]
    [InlineData(false, false, "Visited https://[Filtered]@sentry.io in session")]
    [InlineData(true, false, "Visited https://user@sentry.io in session")]
    [InlineData(false, true, "Visited https://user@sentry.io in session")]
    [InlineData(true, true, "Visited https://user@sentry.io in session")]
    public void CaptureEvent_Redact_Breadcrumbs(bool sendDefaultPii, bool configureDataCollection, string expected)
    {
        // Act
        _fixture.SentryOptions.SendDefaultPii = sendDefaultPii;
        if (configureDataCollection)
        {
            _fixture.SentryOptions.ConfigureDataCollection();
        }
        var scope = new Scope(_fixture.SentryOptions);
        scope.AddBreadcrumb("Visited https://user@sentry.io in session");
        var @event = new SentryEvent();

        // Act
        Envelope envelope = null;
        var sut = _fixture.GetSut();
        sut.Worker.EnqueueEnvelope(Arg.Do<Envelope>(e => envelope = e));
        _ = sut.CaptureEvent(@event, scope);

        // Assert
        envelope.Should().NotBeNull();
        envelope.Items.Count.Should().Be(1);
        var actual = (SentryEvent)(envelope.Items[0].Payload as JsonSerializable)?.Source;
        actual.Should().NotBeNull();
        actual?.Breadcrumbs.Count.Should().Be(1);
        actual?.Breadcrumbs.ToArray()[0].Message.Should().Be(expected);
    }

    [Fact]
    public void CaptureEvent_BeforeEvent_RejectEvent()
    {
        _fixture.SentryOptions.SetBeforeSend((_, _) => null);
        var expectedEvent = new SentryEvent();

        var sut = _fixture.GetSut();
        var actualId = sut.CaptureEvent(expectedEvent, new Scope(_fixture.SentryOptions));

        Assert.Equal(default, actualId);
        _ = _fixture.BackgroundWorker.DidNotReceive().EnqueueEnvelope(Arg.Any<Envelope>());
    }

    [Fact]
    public void CaptureEvent_BeforeEvent_RejectEvent_RecordsDiscard()
    {
        _fixture.SentryOptions.SetBeforeSend((_, _) => null);

        var sut = _fixture.GetSut();
        _ = sut.CaptureEvent(new SentryEvent());

        _fixture.ClientReportRecorder.Received(1)
            .RecordDiscardedEvent(DiscardReason.BeforeSend, DataCategory.Error);
    }

    [Fact]
    public void CaptureEvent_BeforeSendThrows_DropsEventAndRecordsDiscard()
    {
        var exception = new InvalidOperationException("callback failed");
        _fixture.SentryOptions.SetBeforeSend((_, _) => throw exception);
        _fixture.SentryOptions.AddDiagnosticLoggerSubstitute();
        var @event = new SentryEvent();

        var sut = _fixture.GetSut();
        var id = sut.CaptureEvent(@event);

        id.Should().Be(SentryId.Empty);
        _ = _fixture.BackgroundWorker.DidNotReceive().EnqueueEnvelope(Arg.Any<Envelope>());
        _fixture.ClientReportRecorder.Received(1)
            .RecordDiscardedEvent(DiscardReason.CallbackError, DataCategory.Error);
        _fixture.SentryOptions.ReceivedLogError(exception, "The BeforeSend callback threw an exception. The event will be dropped.");
    }

    [Fact]
    public void CaptureEvent_BeforeSendThrows_DoesNotAttachFailureToEvent()
    {
        _fixture.SentryOptions.SetBeforeSend((_, _) => throw new InvalidOperationException("callback failed"));
        var @event = new SentryEvent();

        var sut = _fixture.GetSut();
        _ = sut.CaptureEvent(@event);

        @event.Breadcrumbs.Should().BeEmpty();
    }

    [Fact]
    public void CaptureEvent_EventProcessor_RejectEvent_RecordsDiscard()
    {
        var processor = Substitute.For<ISentryEventProcessor>();
        processor.Process(Arg.Any<SentryEvent>()).ReturnsNull();

        _fixture.SentryOptions.AddEventProcessor(processor);

        var sut = _fixture.GetSut();
        _ = sut.CaptureEvent(new SentryEvent());

        _fixture.ClientReportRecorder.Received(1)
            .RecordDiscardedEvent(DiscardReason.EventProcessor, DataCategory.Error);
    }

    [Fact]
    public void CaptureEvent_EventProcessorThrows_DropsEventAndRecordsDiscard()
    {
        var processor = Substitute.For<ISentryEventProcessor>();
        processor.Process(Arg.Any<SentryEvent>()).Throws(new InvalidOperationException());

        _fixture.SentryOptions.AddEventProcessor(processor);

        var sut = _fixture.GetSut();
        var id = sut.CaptureEvent(new SentryEvent());

        id.Should().Be(SentryId.Empty);
        _fixture.BackgroundWorker.DidNotReceive().EnqueueEnvelope(Arg.Any<Envelope>());
        _fixture.ClientReportRecorder.Received(1)
            .RecordDiscardedEvent(DiscardReason.CallbackError, DataCategory.Error);
    }

    [Fact]
    public void CaptureEvent_DelegateEventProcessorThrows_DropsEventAndRecordsDiscard()
    {
        var scope = new Scope(_fixture.SentryOptions);
        scope.AddEventProcessor(_ => throw new InvalidOperationException());

        var id = _fixture.GetSut().CaptureEvent(new SentryEvent(), scope);

        id.Should().Be(SentryId.Empty);
        _fixture.ClientReportRecorder.Received(1)
            .RecordDiscardedEvent(DiscardReason.CallbackError, DataCategory.Error);
    }

    [Fact]
    public void CaptureEvent_SdkEventProcessorThrows_SendsEventWithoutDiscard()
    {
        var exception = new InvalidOperationException("processor failed");
        var sdkProcessor = Substitute.For<ISentryEventProcessor, ISdkProcessor>();
        sdkProcessor.Process(Arg.Any<SentryEvent>()).Throws(exception);
        var nextProcessor = Substitute.For<ISentryEventProcessor>();
        nextProcessor.Process(Arg.Any<SentryEvent>()).Returns(c => c.Arg<SentryEvent>());
        _fixture.SentryOptions.AddEventProcessor(sdkProcessor);
        _fixture.SentryOptions.AddEventProcessor(nextProcessor);
        _fixture.SentryOptions.AddDiagnosticLoggerSubstitute();
        var evt = new SentryEvent();

        var id = _fixture.GetSut().CaptureEvent(evt);

        id.Should().Be(evt.EventId);
        nextProcessor.Received(1).Process(evt);
        _ = _fixture.BackgroundWorker.Received(1).EnqueueEnvelope(Arg.Any<Envelope>());
        _fixture.ClientReportRecorder.DidNotReceive()
            .RecordDiscardedEvent(Arg.Any<DiscardReason>(), Arg.Any<DataCategory>(), Arg.Any<int>());
        _fixture.SentryOptions.ReceivedLogError(exception, "Event processor {0} threw an exception. Continuing with the remaining processors.");
    }

    [Fact]
    public void CaptureEvent_ExceptionFilter_RecordsDiscard()
    {
        var filter = Substitute.For<IExceptionFilter>();
        filter.Filter(Arg.Any<Exception>()).Returns(true);

        _fixture.SentryOptions.AddExceptionFilter(filter);

        var sut = _fixture.GetSut();
        _ = sut.CaptureException(new Exception());

        _fixture.ClientReportRecorder.Received(1)
            .RecordDiscardedEvent(DiscardReason.EventProcessor, DataCategory.Error);
    }

    [Fact]
    public void CaptureEvent_ExceptionFilterThrows_DropsEventAndRecordsDiscard()
    {
        var exception = new InvalidOperationException("filter failed");
        var filter = Substitute.For<IExceptionFilter>();
        filter.Filter(Arg.Any<Exception>()).Throws(exception);
        _fixture.SentryOptions.AddExceptionFilter(filter);
        _fixture.SentryOptions.AddDiagnosticLoggerSubstitute();

        var id = _fixture.GetSut().CaptureException(new Exception());

        id.Should().Be(SentryId.Empty);
        _ = _fixture.BackgroundWorker.DidNotReceive().EnqueueEnvelope(Arg.Any<Envelope>());
        _fixture.ClientReportRecorder.Received(1)
            .RecordDiscardedEvent(DiscardReason.CallbackError, DataCategory.Error);
        _fixture.SentryOptions.ReceivedLogError(exception, "Exception filter {0} threw an exception. The event will be dropped.");
    }

    [Fact]
    public void CaptureEvent_ExceptionFilterThrowsForInnerException_DropsEventAndRecordsDiscard()
    {
        var filter = Substitute.For<IExceptionFilter>();
        filter.Filter(Arg.Is<Exception>(e => e is InvalidOperationException)).Throws(new ArgumentException("filter failed"));
        _fixture.SentryOptions.AddExceptionFilter(filter);

        var id = _fixture.GetSut().CaptureException(new AggregateException(new InvalidOperationException()));

        id.Should().Be(SentryId.Empty);
        _ = _fixture.BackgroundWorker.DidNotReceive().EnqueueEnvelope(Arg.Any<Envelope>());
        _fixture.ClientReportRecorder.Received(1)
            .RecordDiscardedEvent(DiscardReason.CallbackError, DataCategory.Error);
        _fixture.ClientReportRecorder.DidNotReceive()
            .RecordDiscardedEvent(DiscardReason.EventProcessor, Arg.Any<DataCategory>(), Arg.Any<int>());
    }

    [Fact]
    public void CaptureEvent_BeforeSend_GetsHint()
    {
        SentryHint received = null;
        _fixture.SentryOptions.SetBeforeSend((e, h) =>
        {
            received = h;
            return e;
        });

        var @event = new SentryEvent();
        var hint = new SentryHint();

        var sut = _fixture.GetSut();
        _ = sut.CaptureEvent(@event, hint: hint);

        Assert.Same(hint, received);
    }

    [Fact]
    public void CaptureEvent_BeforeSend_Gets_ScopeAttachments()
    {
        // Arrange
        SentryHint hint = null;
        _fixture.SentryOptions.SetBeforeSend((e, h) =>
        {
            hint = h;
            return e;
        });
        var scope = new Scope(_fixture.SentryOptions);
        scope.AddAttachment(AttachmentHelper.FakeAttachment("foo.txt"));
        scope.AddAttachment(AttachmentHelper.FakeAttachment("bar.txt"));

        var sut = _fixture.GetSut();

        // Act
        _ = sut.CaptureEvent(new SentryEvent(), scope);

        // Assert
        hint.Should().NotBeNull();
        hint.Attachments.Should().Contain(scope.Attachments);
    }

    [Fact]
    public void CaptureEvent_BeforeSendAddsAttachment_EnvelopeContainsAttachment()
    {
        // Arrange
        _fixture.SentryOptions.SetBeforeSend((e, h) =>
        {
            h.Attachments.Add(AttachmentHelper.FakeAttachment("foo.txt"));
            return e;
        });

        var sut = _fixture.GetSut();
        Envelope envelope = null;
        sut.Worker.EnqueueEnvelope(Arg.Do<Envelope>(e => envelope = e));

        // Act
        _ = sut.CaptureEvent(new SentryEvent());

        // Assert
        envelope.Should().NotBeNull();
        envelope.Items.Count.Should().Be(2);
        Assert.True(envelope.Items[1].Header.ContainsKey("filename"));
        Assert.True((string)envelope.Items[1].Header["filename"] == "foo.txt");
    }

    [Fact]
    public void CaptureEvent_EventProcessor_Gets_Hint()
    {
        // Arrange
        var processor = Substitute.For<ISentryEventProcessorWithHint>();
        processor.Process(Arg.Any<SentryEvent>(), Arg.Any<SentryHint>()).Returns(new SentryEvent());
        _fixture.SentryOptions.AddEventProcessor(processor);

        // Act
        var sut = _fixture.GetSut();
        _ = sut.CaptureEvent(new SentryEvent());

        // Assert
        processor.Received(1).Process(Arg.Any<SentryEvent>(), Arg.Any<SentryHint>());
    }

    [Fact]
    public void CaptureEvent_EventProcessor_Gets_ScopeAttachments()
    {
        // Arrange
        var processor = Substitute.For<ISentryEventProcessorWithHint>();
        SentryHint hint = null;
        processor.Process(Arg.Any<SentryEvent>(), Arg.Do<SentryHint>(h => hint = h)).Returns(new SentryEvent());
        _fixture.SentryOptions.AddEventProcessor(processor);

        var scope = new Scope(_fixture.SentryOptions);
        scope.AddAttachment(AttachmentHelper.FakeAttachment("foo.txt"));

        // Act
        var sut = _fixture.GetSut();
        _ = sut.CaptureEvent(new SentryEvent(), scope);

        // Assert
        hint.Should().NotBeNull();
        hint.Attachments.Should().Contain(scope.Attachments);
    }

    [Fact]
    public void CaptureEvent_Gets_ScopeAttachments()
    {
        // Arrange
        var scope = new Scope(_fixture.SentryOptions);
        scope.AddAttachment(AttachmentHelper.FakeAttachment("foo.txt"));
        scope.AddAttachment(AttachmentHelper.FakeAttachment("bar.txt"));

        var sut = _fixture.GetSut();

        // Act
        sut.CaptureEvent(new SentryEvent(), scope);

        // Assert
        sut.Worker.Received(1).EnqueueEnvelope(Arg.Is<Envelope>(envelope =>
            envelope.Items.Count(item => item.TryGetType() == "attachment") == 2));
    }

    [Fact]
    public void CaptureEvent_Gets_HintAttachments()
    {
        // Arrange
        var scope = new Scope(_fixture.SentryOptions);
        _fixture.SentryOptions.SetBeforeSend((e, h) =>
        {
            h.Attachments.Add(AttachmentHelper.FakeAttachment("foo.txt"));
            h.Attachments.Add(AttachmentHelper.FakeAttachment("bar.txt"));
            return e;
        });

        var sut = _fixture.GetSut();

        // Act
        sut.CaptureEvent(new SentryEvent(), scope);

        // Assert
        sut.Worker.Received(1).EnqueueEnvelope(Arg.Is<Envelope>(envelope =>
            envelope.Items.Count(item => item.TryGetType() == "attachment") == 2));
    }

    [Fact]
    public void CaptureEvent_Gets_ScopeAndHintAttachments()
    {
        // Arrange
        var scope = new Scope(_fixture.SentryOptions);
        scope.AddAttachment(AttachmentHelper.FakeAttachment("foo.txt"));
        _fixture.SentryOptions.SetBeforeSend((e, h) =>
        {
            h.Attachments.Add(AttachmentHelper.FakeAttachment("bar.txt"));
            return e;
        });

        var sut = _fixture.GetSut();

        // Act
        sut.CaptureEvent(new SentryEvent(), scope);

        // Assert
        sut.Worker.Received(1).EnqueueEnvelope(Arg.Is<Envelope>(envelope =>
            envelope.Items.Count(item => item.TryGetType() == "attachment") == 2));
    }

    [Fact]
    public void CaptureEvent_CanRemove_ScopetAttachment()
    {
        // Arrange
        var scope = new Scope(_fixture.SentryOptions);
        scope.AddAttachment(AttachmentHelper.FakeAttachment("foo.txt"));
        scope.AddAttachment(AttachmentHelper.FakeAttachment("bar.txt"));
        _fixture.SentryOptions.SetBeforeSend((e, h) =>
        {
            var attachment = h.Attachments.FirstOrDefault(a => a.FileName == "bar.txt");
            h.Attachments.Remove(attachment);

            return e;
        });

        var sut = _fixture.GetSut();

        // Act
        sut.CaptureEvent(new SentryEvent(), scope);

        // Assert
        sut.Worker.Received(1).EnqueueEnvelope(Arg.Is<Envelope>(envelope =>
            envelope.Items.Count(item => item.TryGetType() == "attachment") == 1));
    }

    [Fact]
    public void CaptureEvent_BeforeSend_ModifyEvent()
    {
        SentryEvent received = null;
        _fixture.SentryOptions.SetBeforeSend((e, _) => received = e);

        var @event = new SentryEvent();

        var sut = _fixture.GetSut();
        _ = sut.CaptureEvent(@event);

        Assert.Same(@event, received);
    }

    [Fact]
    public void CaptureEvent_LevelOnScope_OverridesLevelOnEvent()
    {
        const SentryLevel expected = SentryLevel.Fatal;
        var @event = new SentryEvent
        {
            Level = SentryLevel.Fatal
        };
        var scope = new Scope
        {
            Level = expected
        };

        var sut = _fixture.GetSut();
        _ = sut.CaptureEvent(@event, scope);

        Assert.Equal(expected, @event.Level);
    }

    [Fact]
    public void CaptureEvent_SamplingLowest_DropsEvent()
    {
        // Smallest value allowed. Should always drop
        _fixture.SentryOptions.SampleRate = float.Epsilon;
        var @event = new SentryEvent();

        var sut = _fixture.GetSut();

        Assert.Equal(default, sut.CaptureEvent(@event));
    }

    [Fact]
    public void CaptureEvent_SampleDrop_RecordsDiscard()
    {
        _fixture.SentryOptions.SampleRate = float.Epsilon;

        var @event = new SentryEvent();

        var sut = _fixture.GetSut();
        _ = sut.CaptureEvent(@event);

        _fixture.ClientReportRecorder.Received(1)
            .RecordDiscardedEvent(DiscardReason.SampleRate, DataCategory.Error);
    }

    [Theory]
    [InlineData(0.6f, "sample_rate")] // Sample rand is greater than the sample rate
    [InlineData(0.4f, "backpressure")] // Sample is dropped due to downsampling
    public void CaptureEvent_SampleDrop_RecordsCorrectDiscardReason(double sampleRand, string discardReason)
    {
        // Arrange
        _fixture.RandomValuesFactory = Substitute.For<RandomValuesFactory>();
        _fixture.RandomValuesFactory.NextDouble().Returns(sampleRand);
        _fixture.SentryOptions.SampleRate = 0.5f;
        var logger = Substitute.For<IDiagnosticLogger>();
        _fixture.BackpressureMonitor = new BackpressureMonitor(logger, null, false);
        _fixture.BackpressureMonitor.SetDownsampleLevel(1);
        var sut = _fixture.GetSut();

        // Act
        var @event = new SentryEvent();
        _ = sut.CaptureEvent(@event);

        // Assert
        var expectedReason = new DiscardReason(discardReason);
        _fixture.ClientReportRecorder.Received(1).RecordDiscardedEvent(expectedReason, DataCategory.Error);
    }

    [Fact]
    public void CaptureEvent_SamplingHighest_SendsEvent()
    {
        // Largest value allowed. Should always send
        _fixture.SentryOptions.SampleRate = 1;
        SentryEvent received = null;
        _fixture.SentryOptions.SetBeforeSend((e, _) => received = e);

        var @event = new SentryEvent();

        var sut = _fixture.GetSut();

        _ = sut.CaptureEvent(@event);

        Assert.Same(@event, received);
    }

    [Fact]
    public void CaptureEvent_SamplingNull_DropsEvent()
    {
        _fixture.SentryOptions.SampleRate = null;
        SentryEvent received = null;
        _fixture.SentryOptions.SetBeforeSend((e, _) => received = e);

        var @event = new SentryEvent();

        var sut = _fixture.GetSut();

        _ = sut.CaptureEvent(@event);

        Assert.Same(@event, received);
    }

    [Theory]
    [InlineData(0.25f, 0)]
    [InlineData(0.50f, 0)]
    [InlineData(0.75f, 0)]
    [InlineData(0.25f, 1)]
    [InlineData(0.50f, 1)]
    [InlineData(0.75f, 1)]
    [InlineData(0.25f, 3)]
    [InlineData(0.50f, 3)]
    [InlineData(0.75f, 3)]
    public void CaptureEvent_WithSampleRate_AppropriateDistribution(float sampleRate, int downsampleLevel)
    {
        // Arrange
        var now = DateTimeOffset.UtcNow;
        var clock = new MockClock(now);
        _fixture.BackpressureMonitor = new BackpressureMonitor(null, clock, enablePeriodicHealthCheck: false);
        _fixture.BackpressureMonitor.SetDownsampleLevel(downsampleLevel);
        _fixture.SentryOptions.SampleRate = sampleRate;

        const int numEvents = 1000;
        const double allowedRelativeDeviation = 0.15;
        const uint allowedDeviation = (uint)(allowedRelativeDeviation * numEvents);
        var expectedSampled = (int)(numEvents * sampleRate * _fixture.BackpressureMonitor.DownsampleFactor);

        // This test expects an approximate uniform distribution of random numbers, so we'll retry a few times.
        TestHelpers.RetryTest(maxAttempts: 3, _output, () =>
        {
            // Act
            var client = _fixture.GetSut();
            var countSampled = 0;
            for (var i = 0; i < numEvents; i++)
            {
                var id = client.CaptureMessage($"Test[{i}]");
                if (id != SentryId.Empty)
                {
                    countSampled++;
                }
            }

            // Assert
            countSampled.Should().BeCloseTo(expectedSampled, allowedDeviation);
        });
    }

    [Fact]
    public void CaptureEvent_Processing_Order()
    {
        // Arrange
        var @event = new SentryEvent(new Exception());
        var processingOrder = new List<string>();

        var exceptionFilter = Substitute.For<IExceptionFilter>();
        exceptionFilter.Filter(Arg.Do<Exception>(_ =>
            processingOrder.Add("exceptionFilter")
            )).Returns(false);
        _fixture.SentryOptions.ExceptionFilters.Add(exceptionFilter);

        var exceptionProcessor = Substitute.For<ISentryEventExceptionProcessor>();
        exceptionProcessor
            .When(x => x.Process(Arg.Any<Exception>(), Arg.Any<SentryEvent>()))
            .Do(_ => processingOrder.Add("exceptionProcessor"));
        var scope = new Scope(_fixture.SentryOptions);
        scope.ExceptionProcessors.Add(exceptionProcessor);

        var eventProcessor = Substitute.For<ISentryEventProcessor>();
        eventProcessor.Process(default).ReturnsForAnyArgs(_ =>
        {
            processingOrder.Add("eventProcessor");
            return @event;
        });
        _fixture.SentryOptions.AddEventProcessor(eventProcessor);

        _fixture.SentryOptions.SetBeforeSend((e, _) =>
        {
            processingOrder.Add("SetBeforeSend");
            return e;
        });

        _fixture.SessionManager.When(x => x.ReportError())
            .Do(_ => processingOrder.Add("UpdateSession"));

        var logger = Substitute.For<IDiagnosticLogger>();
        logger.IsEnabled(Arg.Any<SentryLevel>()).Returns(true);
        logger.When(x => x.Log(Arg.Any<SentryLevel>(), Arg.Is("Event sampled in.")))
            .Do(_ => processingOrder.Add("SampleRate"));
        _fixture.SentryOptions.DiagnosticLogger = logger;
        _fixture.SentryOptions.Debug = true;

        // Act
        var client = _fixture.GetSut();
        client.CaptureEvent(@event, scope);

        // Assert
        // See https://github.com/getsentry/sentry-dotnet/issues/1599
        var expectedOrder = new List<string>()
        {
            "exceptionFilter",
            "exceptionProcessor",
            "eventProcessor",
            "SetBeforeSend",
            "UpdateSession",
            "SampleRate"
        };
        processingOrder.Should().Equal(expectedOrder);
    }

    [Fact]
    public void CaptureEvent_SessionRunningAndHasException_ReportsErrorButDoesNotEndSession()
    {
        _fixture.BackgroundWorker.EnqueueEnvelope(Arg.Do<Envelope>(envelope =>
        {
            var sessionItems = envelope.Items.Where(x => x.TryGetType() == "session");
            foreach (var item in sessionItems)
            {
                var session = (SessionUpdate)((JsonSerializable)item.Payload).Source;
                Assert.Equal(1, session.ErrorCount);
                Assert.Null(session.EndStatus);
            }
        }));
        _fixture.SessionManager = new GlobalSessionManager(_fixture.SentryOptions);
        _fixture.SessionManager.StartSession();

        _fixture.GetSut().CaptureEvent(new SentryEvent(new Exception("test exception")));
    }

    [Fact]
    public void CaptureEvent_SessionRunningAndHasTerminalException_ReportsErrorAndEndsSessionAsCrashed()
    {
        _fixture.BackgroundWorker.EnqueueEnvelope(Arg.Do<Envelope>(envelope =>
        {
            var sessionItems = envelope.Items.Where(x => x.TryGetType() == "session");
            foreach (var item in sessionItems)
            {
                var session = (SessionUpdate)((JsonSerializable)item.Payload).Source;
                Assert.Equal(1, session.ErrorCount);
                Assert.NotNull(session.EndStatus);
                Assert.Equal(SessionEndStatus.Crashed, session.EndStatus);
            }
        }));
        _fixture.SessionManager = new GlobalSessionManager(_fixture.SentryOptions);
        _fixture.SessionManager.StartSession();

        var exception = new Exception("test exception");
        exception.SetSentryMechanism("test mechanism", handled: false);
        _fixture.GetSut().CaptureEvent(new SentryEvent(exception));
    }

    [Fact]
    public void CaptureEvent_Release_SetFromOptions()
    {
        const string expectedRelease = "release number";
        _fixture.SentryOptions.Release = expectedRelease;

        var @event = new SentryEvent();

        var sut = _fixture.GetSut();
        _ = sut.CaptureEvent(@event);

        Assert.Equal(expectedRelease, @event.Release);
    }

    [Fact]
    public void CaptureEvent_Distribution_SetFromOptions()
    {
        const string expectedDistribution = "some distribution";
        _fixture.SentryOptions.Distribution = expectedDistribution;

        var @event = new SentryEvent();

        var sut = _fixture.GetSut();
        _ = sut.CaptureEvent(@event);

        Assert.Equal(expectedDistribution, @event.Distribution);
    }

    [Fact]
    public void CaptureEvent_DisposedClient_DoesNotThrow()
    {
        var sut = _fixture.GetSut();
        sut.Dispose();
        var @event = new SentryEvent();
        sut.CaptureEvent(@event);
    }

    [Fact]
    public void Dispose_should_only_flush()
    {
        // Arrange
        var client = _fixture.GetSut();

        // Act
        client.Dispose();

        //Assert is still usable
        client.CaptureEvent(new SentryEvent { Message = "Test" });
    }

    [Fact]
    public void CaptureFeedback_DisposedClient_DoesNotThrow()
    {
        // Arrange
        var feedback = new SentryFeedback("Everything is great!");

        var sut = _fixture.GetSut();
        sut.Dispose();

        // Act
        var id = sut.CaptureFeedback(feedback, out var result);

        // Assert
        result.Should().Be(CaptureFeedbackResult.Success);
        id.Should().NotBe(SentryId.Empty);
    }

    [Fact]
    public void CaptureFeedback_NoMessage_FeedbackIgnored()
    {
        //Arrange
        var sut = _fixture.GetSut();
        var feedback = new SentryFeedback(string.Empty);

        //Act
        var id = sut.CaptureFeedback(feedback, out var result);

        //Assert
        _ = sut.Worker.DidNotReceive().EnqueueEnvelope(Arg.Any<Envelope>());
        result.Should().Be(CaptureFeedbackResult.EmptyMessage);
        id.Should().Be(SentryId.Empty);
    }

    [Fact]
    public void CaptureFeedback_ValidUserFeedback_FeedbackRegistered()
    {
        //Arrange
        var sut = _fixture.GetSut();
        var feedback = new SentryFeedback("Everything is great!");

        //Act
        var result = sut.CaptureFeedback(feedback);

        //Assert
        _ = sut.Worker.Received(1).EnqueueEnvelope(Arg.Any<Envelope>());
        result.Should().NotBe(SentryId.Empty);
    }

    [Fact]
    public void CaptureFeedback_WithScope_ScopeCopiedToEvent()
    {
        //Arrange
        const string expectedBreadcrumb = "test";
        var scope = new Scope(_fixture.SentryOptions);
        scope.AddBreadcrumb(expectedBreadcrumb);
        scope.Level = SentryLevel.Warning;
        var feedback = new SentryFeedback("Everything is great!");
        var sut = _fixture.GetSut();

        Envelope envelope = null;
        sut.Worker.When(w => w.EnqueueEnvelope(Arg.Any<Envelope>()))
            .Do(callback => envelope = callback.Arg<Envelope>());

        //Act
        var result = sut.CaptureFeedback(feedback, scope);

        //Assert
        result.Should().NotBe(SentryId.Empty);
        _ = sut.Worker.Received(1).EnqueueEnvelope(Arg.Any<Envelope>());
        envelope.Should().NotBeNull();
        envelope.Items.Should().Contain(item => item.TryGetType() == EnvelopeItem.TypeValueFeedback);
        var item = envelope.Items.First(x => x.TryGetType() == EnvelopeItem.TypeValueFeedback);
        var @event = (SentryEvent)((JsonSerializable)item.Payload).Source;
        @event.Level.Should().Be(scope.Level);
        Assert.Equal(scope.Breadcrumbs, @event.Breadcrumbs);
    }

    [Fact]
    public void CaptureFeedback_WithEventProcessor_EventProcessorApplied()
    {
        //Arrange
        var feedback = new SentryFeedback("Everything is great!");
        var eventProcessor = Substitute.For<ISentryEventProcessor>();
        eventProcessor.Process(Arg.Any<SentryEvent>()).Returns(e =>
        {
            var evt = (SentryEvent)e[0];
            evt.Environment = "testing 123";
            return evt;
        });
        _fixture.SentryOptions.AddEventProcessor(eventProcessor);
        var sut = _fixture.GetSut();

        Envelope envelope = null;
        sut.Worker.When(w => w.EnqueueEnvelope(Arg.Any<Envelope>()))
            .Do(callback => envelope = callback.Arg<Envelope>());

        //Act
        var result = sut.CaptureFeedback(feedback);

        //Assert
        result.Should().NotBe(SentryId.Empty);
        _ = sut.Worker.Received(1).EnqueueEnvelope(Arg.Any<Envelope>());
        envelope.Should().NotBeNull();
        envelope.Items.Should().Contain(item => item.TryGetType() == EnvelopeItem.TypeValueFeedback);
        var item = envelope.Items.First(x => x.TryGetType() == EnvelopeItem.TypeValueFeedback);
        var @event = (SentryEvent)((JsonSerializable)item.Payload).Source;
        @event.Environment.Should().Be("testing 123");
        @event.Sdk.InternalPackages.Should().ContainSingle().Which.Name.Should().Be("nuget:sentry.dotnet");
    }

    [Fact]
    public void CaptureFeedback_EventDropped_SendsClientReport()
    {
        //Arrange
        var feedback = new SentryFeedback("Everything is great!");
        var eventProcessor = Substitute.For<ISentryEventProcessor>();
        eventProcessor.Process(Arg.Any<SentryEvent>()).Returns(_ => null);
        _fixture.SentryOptions.AddEventProcessor(eventProcessor);
        var sut = _fixture.GetSut();

        //Act
        var id = sut.CaptureFeedback(feedback, out var result);

        //Assert
        result.Should().Be(CaptureFeedbackResult.DroppedByEventProcessor);
        id.Should().Be(SentryId.Empty);
        var expectedReason = DiscardReason.EventProcessor;
        _fixture.ClientReportRecorder.Received(1).RecordDiscardedEvent(expectedReason, DataCategory.Feedback);
    }

    [Fact]
    public void CaptureFeedback_BeforeSendFeedbackSet_CallbackInvokedAndMutationApplied()
    {
        //Arrange
        var feedback = new SentryFeedback("Everything is great!");
        SentryEvent received = null;
        _fixture.SentryOptions.SetBeforeSendFeedback((@event, _) =>
        {
            received = @event;
            @event.SetTag("scrubbed", "true");
            return @event;
        });
        var sut = _fixture.GetSut();

        Envelope envelope = null;
        sut.Worker.When(w => w.EnqueueEnvelope(Arg.Any<Envelope>()))
            .Do(callback => envelope = callback.Arg<Envelope>());

        //Act
        var id = sut.CaptureFeedback(feedback, out var result);

        //Assert
        result.Should().Be(CaptureFeedbackResult.Success);
        id.Should().NotBe(SentryId.Empty);
        received.Should().NotBeNull();
        received.Contexts.Feedback.Should().NotBeNull();
        received.Contexts.Feedback!.Message.Should().Be("Everything is great!");
        var item = envelope.Items.First(x => x.TryGetType() == EnvelopeItem.TypeValueFeedback);
        var @event = (SentryEvent)((JsonSerializable)item.Payload).Source;
        @event.Tags.Should().Contain(new KeyValuePair<string, string>("scrubbed", "true"));
    }

    [Fact]
    public void CaptureFeedback_BeforeSendFeedbackSet_ReceivesHintFromCaller()
    {
        //Arrange
        var feedback = new SentryFeedback("Everything is great!");
        var hint = new SentryHint();
        var attachment = AttachmentHelper.FakeAttachment("scrub-me.txt");
        hint.Attachments.Add(attachment);
        SentryHint receivedHint = null;
        _fixture.SentryOptions.SetBeforeSendFeedback((@event, h) =>
        {
            receivedHint = h;
            return @event;
        });
        var sut = _fixture.GetSut();

        //Act
        var id = sut.CaptureFeedback(feedback, out var result, null, hint);

        //Assert
        result.Should().Be(CaptureFeedbackResult.Success);
        id.Should().NotBe(SentryId.Empty);
        receivedHint.Should().BeSameAs(hint);
        receivedHint.Attachments.Should().Contain(attachment);
    }

    [Fact]
    public void CaptureFeedback_BeforeSendFeedbackReturnsNull_FeedbackDropped()
    {
        //Arrange
        var feedback = new SentryFeedback("Everything is great!");
        _fixture.SentryOptions.SetBeforeSendFeedback((SentryEvent _) => null);
        var sut = _fixture.GetSut();

        //Act
        var id = sut.CaptureFeedback(feedback, out var result);

        //Assert
        result.Should().Be(CaptureFeedbackResult.DroppedByBeforeSendFeedback);
        id.Should().Be(SentryId.Empty);
        _ = sut.Worker.DidNotReceive().EnqueueEnvelope(Arg.Any<Envelope>());
        _fixture.ClientReportRecorder.Received(1).RecordDiscardedEvent(DiscardReason.BeforeSend, DataCategory.Feedback);
    }

    [Fact]
    public void CaptureFeedback_BeforeSendFeedbackThrows_FeedbackDropped()
    {
        //Arrange
        var feedback = new SentryFeedback("Everything is great!");
        _fixture.SentryOptions.SetBeforeSendFeedback((SentryEvent _) => throw new InvalidOperationException("boom"));
        var sut = _fixture.GetSut();

        //Act
        var id = sut.CaptureFeedback(feedback, out var result);

        //Assert
        result.Should().Be(CaptureFeedbackResult.DroppedByBeforeSendFeedback);
        id.Should().Be(SentryId.Empty);
        _ = sut.Worker.DidNotReceive().EnqueueEnvelope(Arg.Any<Envelope>());
        _fixture.ClientReportRecorder.Received(1).RecordDiscardedEvent(DiscardReason.CallbackError, DataCategory.Feedback);
    }

    [Fact]
    public void CaptureFeedback_EnqueueFails_ReturnsUnknownError()
    {
        //Arrange
        var feedback = new SentryFeedback("Everything is great!");
        _fixture.BackgroundWorker.EnqueueEnvelope(Arg.Any<Envelope>()).Returns(false);
        var sut = _fixture.GetSut();

        //Act
        var id = sut.CaptureFeedback(feedback, out var result);

        //Assert
        result.Should().Be(CaptureFeedbackResult.UnknownError);
        id.Should().Be(SentryId.Empty);
    }

    [Fact]
    public void CaptureFeedback_WithHint_HasHintAttachment()
    {
        //Arrange
        var sut = _fixture.GetSut();
        var feedback = new SentryFeedback("Everything is great!");
        var hint = new SentryHint();
        hint.Attachments.Add(AttachmentHelper.FakeAttachment("foo.txt"));

        //Act
        var result = sut.CaptureFeedback(feedback, null, hint);

        //Assert
        result.Should().NotBe(SentryId.Empty);
        _ = sut.Worker.Received(1).EnqueueEnvelope(Arg.Any<Envelope>());
        sut.Worker.Received(1).EnqueueEnvelope(Arg.Is<Envelope>(envelope =>
            envelope.Items.Count(item => item.TryGetType() == "attachment") == 1));
    }

    [Fact]
    public void CaptureFeedback_FeedbackHasReleaseAndEnvironment()
    {
        // Arrange
        _fixture.SentryOptions.Release = "my-test-release";
        _fixture.SentryOptions.Environment = "my-test-environment";
        Envelope envelope = null;
        var sut = _fixture.GetSut();
        sut.Worker.EnqueueEnvelope(Arg.Do<Envelope>(e => envelope = e));
        var feedback = new SentryFeedback("Test feedback");

        // Act
        var result = sut.CaptureFeedback(feedback);

        // Assert
        result.Should().NotBe(SentryId.Empty);
        var item = envelope.Items.First(x => x.TryGetType() == EnvelopeItem.TypeValueFeedback);
        var @event = (SentryEvent)((JsonSerializable)item.Payload).Source;
        Assert.Equal(_fixture.SentryOptions.Release, @event.Release);
        Assert.Equal(_fixture.SentryOptions.Environment, @event.Environment);
    }

    [Fact]
    public void CaptureTransaction_SampledOut_Dropped()
    {
        // Arrange
        var client = _fixture.GetSut();

        var hub = Substitute.For<IHub>();
        var transaction = new UnsampledTransaction(hub, new TransactionContext("test name", "test operation"));
        transaction.StartChild("span1");
        transaction.StartChild("span2");

        // Act
        client.CaptureTransaction(new SentryTransaction(transaction));

        // Assert
        _ = client.Worker.DidNotReceive().EnqueueEnvelope(Arg.Any<Envelope>());

        var expectedReason = DiscardReason.SampleRate;
        var expectedSpanCount = transaction.Spans.Count + 1; // 1 for each span + one for the root transaction / span
        _fixture.ClientReportRecorder.Received(1).RecordDiscardedEvent(expectedReason, DataCategory.Transaction);
        _fixture.ClientReportRecorder.Received(1).RecordDiscardedEvent(expectedReason, DataCategory.Span, expectedSpanCount);
    }

    [Fact]
    public void CaptureTransaction_ValidTransaction_Sent()
    {
        // Arrange
        var client = _fixture.GetSut();

        // Act
        client.CaptureTransaction(
            new SentryTransaction(
                "test name",
                "test operation"
            )
            {
                IsSampled = true,
                EndTimestamp = DateTimeOffset.Now // finished
            });

        // Assert
        _ = client.Worker.Received(1).EnqueueEnvelope(Arg.Any<Envelope>());
    }

    [Fact]
    public void CaptureTransaction_NoSpanId_Ignored()
    {
        // Arrange
        var client = _fixture.GetSut();

        var transaction = new SentryTransaction(
            "test name",
            "test operation"
        )
        {
            IsSampled = true,
            EndTimestamp = DateTimeOffset.Now // finished
        };

        transaction.Contexts.Trace.SpanId = SpanId.Empty;

        // Act
        client.CaptureTransaction(transaction);

        // Assert
        _ = client.Worker.DidNotReceive().EnqueueEnvelope(Arg.Any<Envelope>());
    }

    [Fact]
    public void CaptureTransaction_NoName_Ignored()
    {
        // Arrange
        var client = _fixture.GetSut();

        // Act
        client.CaptureTransaction(
            new SentryTransaction(
                null!,
                "test operation"
            )
            {
                IsSampled = true,
                EndTimestamp = DateTimeOffset.Now // finished
            });

        // Assert
        _ = client.Worker.DidNotReceive().EnqueueEnvelope(Arg.Any<Envelope>());
    }

    [Fact]
    public void CaptureTransaction_NoOperation_Ignored()
    {
        // Arrange
        var client = _fixture.GetSut();

        // Act
        client.CaptureTransaction(
            new SentryTransaction(
                "test name",
                null!
            )
            {
                IsSampled = true,
                EndTimestamp = DateTimeOffset.Now // finished
            });

        // Assert
        _ = client.Worker.DidNotReceive().EnqueueEnvelope(Arg.Any<Envelope>());
    }

    [Fact]
    public void CaptureTransaction_MatchesIgnoreTransactions_Dropped()
    {
        // Arrange
        _fixture.SentryOptions.IgnoreTransactions = new List<StringOrRegex> { "GET /health" };
        var client = _fixture.GetSut();

        var sentryTransaction = new SentryTransaction("GET /health", "http.server")
        {
            IsSampled = true,
            EndTimestamp = DateTimeOffset.Now // finished
        };

        // Act
        client.CaptureTransaction(sentryTransaction);

        // Assert
        _ = client.Worker.DidNotReceive().EnqueueEnvelope(Arg.Any<Envelope>());

        var expectedSpanCount = sentryTransaction.Spans.Count + 1; // 1 for each span + one for the root transaction
        _fixture.ClientReportRecorder.Received(1).RecordDiscardedEvent(DiscardReason.EventProcessor, DataCategory.Transaction);
        _fixture.ClientReportRecorder.Received(1).RecordDiscardedEvent(DiscardReason.EventProcessor, DataCategory.Span, expectedSpanCount);
    }

    [Fact]
    public void CaptureTransaction_MatchesIgnoreTransactionsRegex_Dropped()
    {
        // Arrange
        _fixture.SentryOptions.IgnoreTransactions = new List<StringOrRegex> { new(new Regex(@"^GET /health/\d+$")) };
        var client = _fixture.GetSut();

        // Act
        client.CaptureTransaction(
            new SentryTransaction("GET /health/123", "http.server")
            {
                IsSampled = true,
                EndTimestamp = DateTimeOffset.Now // finished
            });

        // Assert
        _ = client.Worker.DidNotReceive().EnqueueEnvelope(Arg.Any<Envelope>());
    }

    [Fact]
    public void CaptureTransaction_DoesNotMatchIgnoreTransactions_Sent()
    {
        // Arrange
        _fixture.SentryOptions.IgnoreTransactions = new List<StringOrRegex> { "GET /health" };
        var client = _fixture.GetSut();

        // Act
        client.CaptureTransaction(
            new SentryTransaction("GET /api/users", "http.server")
            {
                IsSampled = true,
                EndTimestamp = DateTimeOffset.Now // finished
            });

        // Assert
        _ = client.Worker.Received(1).EnqueueEnvelope(Arg.Any<Envelope>());
    }

    [Fact]
    public void CaptureTransaction_MatchesIgnoreTransactions_BeforeSendTransactionNotInvoked()
    {
        // Arrange: IgnoreTransactions is applied before the BeforeSendTransaction
        // callback, so the callback must not observe an ignored transaction.
        _fixture.SentryOptions.IgnoreTransactions = new List<StringOrRegex> { "GET /health" };
        var beforeSendTransactionInvoked = false;
        _fixture.SentryOptions.SetBeforeSendTransaction((tx, _) =>
        {
            beforeSendTransactionInvoked = true;
            return tx;
        });
        var client = _fixture.GetSut();

        // Act
        client.CaptureTransaction(
            new SentryTransaction("GET /health", "http.server")
            {
                IsSampled = true,
                EndTimestamp = DateTimeOffset.Now // finished
            });

        // Assert
        beforeSendTransactionInvoked.Should().BeFalse();
        _ = client.Worker.DidNotReceive().EnqueueEnvelope(Arg.Any<Envelope>());
    }

    [Fact]
    public void CaptureTransaction_SampledOutAndMatchesIgnoreTransactions_RecordedAsSampleRate()
    {
        // Arrange: a sampled-out transaction whose name also matches an ignore pattern must be
        // attributed to sampling (the earlier, primary drop reason), not to IgnoreTransactions.
        _fixture.SentryOptions.IgnoreTransactions = new List<StringOrRegex> { "GET /health" };
        var client = _fixture.GetSut();

        var hub = Substitute.For<IHub>();
        var transaction = new UnsampledTransaction(hub, new TransactionContext("GET /health", "http.server"));
        transaction.StartChild("span1");

        // Act
        client.CaptureTransaction(new SentryTransaction(transaction));

        // Assert
        _ = client.Worker.DidNotReceive().EnqueueEnvelope(Arg.Any<Envelope>());

        var expectedSpanCount = transaction.Spans.Count + 1; // 1 for each span + one for the root transaction
        _fixture.ClientReportRecorder.Received(1).RecordDiscardedEvent(DiscardReason.SampleRate, DataCategory.Transaction);
        _fixture.ClientReportRecorder.Received(1).RecordDiscardedEvent(DiscardReason.SampleRate, DataCategory.Span, expectedSpanCount);
        _fixture.ClientReportRecorder.DidNotReceive().RecordDiscardedEvent(DiscardReason.EventProcessor, DataCategory.Transaction);
    }

    [Fact]
    public void CaptureTransaction_NotFinished_Sent()
    {
        // Arrange
        var client = _fixture.GetSut();

        // Act
        client.CaptureTransaction(
            new SentryTransaction(
                "test name",
                "test operation"
            )
            {
                IsSampled = true,
                EndTimestamp = null // not finished
            });

        // Assert
        _ = client.Worker.Received(1).EnqueueEnvelope(Arg.Any<Envelope>());
    }

    [Fact]
    public void CaptureTransaction_DisposedClient_DoesNotThrow()
    {
        var sut = _fixture.GetSut();
        sut.Dispose();
        sut.CaptureTransaction(
            new SentryTransaction(
                "test name",
                "test operation")
            {
                IsSampled = true,
                EndTimestamp = null // not finished
            });
    }

    [Theory]
    [InlineData(false, false, "The URL: https://[Filtered]@sentry.io has PII data in it")]
    [InlineData(true, false, "The URL: https://user@sentry.io has PII data in it")]
    [InlineData(false, true, "The URL: https://user@sentry.io has PII data in it")]
    [InlineData(true, true, "The URL: https://user@sentry.io has PII data in it")]
    public void CaptureTransaction_Redact_Description(bool sendDefaultPii, bool configureDataCollection, string expected)
    {
        // Arrange
        _fixture.SentryOptions.SendDefaultPii = sendDefaultPii;
        if (configureDataCollection)
        {
            _fixture.SentryOptions.ConfigureDataCollection();
        }
        var client = _fixture.GetSut();
        var original = new SentryTransaction(
            "test name",
            "test operation"
        )
        {
            IsSampled = true,
            Description = "The URL: https://user@sentry.io has PII data in it",
            EndTimestamp = DateTimeOffset.Now // finished
        };

        // Act
        Envelope envelope = null;
        client.Worker.EnqueueEnvelope(Arg.Do<Envelope>(e => envelope = e));
        client.CaptureTransaction(original);

        // Assert
        envelope.Should().NotBeNull();
        envelope.Items.Count.Should().Be(1);
        var actual = (envelope.Items[0].Payload as JsonSerializable)?.Source as SentryTransaction;
        actual?.Name.Should().Be(original.Name);
        actual?.Operation.Should().Be(original.Operation);
        actual?.Description.Should().Be(expected);
    }

    [Fact]
    public void CaptureTransaction_BeforeSendTransaction_RejectEvent()
    {
        _fixture.SentryOptions.SetBeforeSendTransaction((_, _) => null);

        var sut = _fixture.GetSut();
        sut.CaptureTransaction(
            new SentryTransaction("test name", "test operation")
            {
                IsSampled = true,
                EndTimestamp = DateTimeOffset.Now // finished
            });

        _ = _fixture.BackgroundWorker.DidNotReceive().EnqueueEnvelope(Arg.Any<Envelope>());
    }

    [Fact]
    public void CaptureTransaction_ScopeContainsAttachments_GetAppliedToHint()
    {
        // Arrange
        var transaction = new SentryTransaction("name", "operation")
        {
            IsSampled = true,
            EndTimestamp = DateTimeOffset.Now // finished
        };
        var attachments = new List<SentryAttachment> {
            AttachmentHelper.FakeAttachment("foo"),
            AttachmentHelper.FakeAttachment("bar")
        };
        var scope = new Scope(_fixture.SentryOptions);
        scope.AddAttachment(attachments[0]);
        scope.AddAttachment(attachments[1]);

        SentryHint hint = null;
        _fixture.SentryOptions.SetBeforeSendTransaction((e, h) =>
        {
            hint = h;
            return e;
        });

        // Act
        _fixture.GetSut().CaptureTransaction(transaction, scope, hint);

        // Assert
        hint.Should().NotBeNull();
        hint.Attachments.Should().Contain(attachments);
    }

    [Fact]
    public void CaptureTransaction_AttachmentWithAddToTransactionsTrue_IncludedInEnvelope()
    {
        // Arrange
        var transaction = new SentryTransaction("name", "operation")
        {
            IsSampled = true,
            EndTimestamp = DateTimeOffset.Now
        };
        var attachment = AttachmentHelper.FakeAttachment("include.txt", addToTransactions: true);
        var scope = new Scope(_fixture.SentryOptions);
        scope.AddAttachment(attachment);
        var sut = _fixture.GetSut();

        // Act
        sut.CaptureTransaction(transaction, scope, null);

        // Assert
        sut.Worker.Received(1).EnqueueEnvelope(Arg.Is<Envelope>(envelope =>
            envelope.Items.Count(item => item.TryGetType() == "attachment") == 1));
    }

    [Fact]
    public void CaptureTransaction_AttachmentWithAddToTransactionsFalse_ExcludedFromEnvelope()
    {
        // Arrange
        var transaction = new SentryTransaction("name", "operation")
        {
            IsSampled = true,
            EndTimestamp = DateTimeOffset.Now
        };
        var scope = new Scope(_fixture.SentryOptions);
        scope.AddAttachment(AttachmentHelper.FakeAttachment("exclude.txt")); // default: AddToTransactions = false
        var sut = _fixture.GetSut();

        // Act
        sut.CaptureTransaction(transaction, scope, null);

        // Assert
        sut.Worker.Received(1).EnqueueEnvelope(Arg.Is<Envelope>(envelope =>
            envelope.Items.Count(item => item.TryGetType() == "attachment") == 0));
    }

    [Fact]
    public void CaptureTransaction_NullAttachmentInHint_DoesNotThrowAndSkipsNull()
    {
        // Arrange
        var transaction = new SentryTransaction("name", "operation")
        {
            IsSampled = true,
            EndTimestamp = DateTimeOffset.Now
        };
        var scope = new Scope(_fixture.SentryOptions);
        var sut = _fixture.GetSut();

        // A null entry in the hint's attachments must not crash transaction capture.
        var hint = new SentryHint();
        hint.Attachments.Add(null!);
        hint.Attachments.Add(AttachmentHelper.FakeAttachment("include.txt", addToTransactions: true));

        // Act
        var capture = () => sut.CaptureTransaction(transaction, scope, hint);

        // Assert
        capture.Should().NotThrow();
        sut.Worker.Received(1).EnqueueEnvelope(Arg.Is<Envelope>(envelope =>
            envelope.Items.Count(item => item.TryGetType() == "attachment") == 1));
    }

    [SkippableFact]
    public void CaptureTransaction_UserIsNull_SetsFallbackUserId()
    {
#if NET5_0_OR_GREATER
        Skip.If(System.OperatingSystem.IsAndroid() || System.OperatingSystem.IsIOS(),
            $"On mobile, User.Id is set by {nameof(GlobalRootScopeIntegration)} at startup, not the enricher.");
#endif
        // Arrange
        // In global mode the userid gets set at app startup via the GlobalRootScopeIntegration, rather than by an
        // enricher during capture... so this functionality in SentryClient only works when IsGlobalModeEnabled is false
        _fixture.SentryOptions.IsGlobalModeEnabled = false;
        var transaction = new SentryTransaction("name", "operation")
        {
            IsSampled = true,
            EndTimestamp = DateTimeOffset.Now // finished
        };
        var scope = new Scope(_fixture.SentryOptions);

        // Act
        _fixture.GetSut().CaptureTransaction(transaction, scope, null);

        // Assert
        transaction.User.Id.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void CaptureTransaction_AddedTransactionProcessor_ReceivesHint()
    {
        // Arrange
        var processor = Substitute.For<ISentryTransactionProcessorWithHint>();
        processor.Process(Arg.Any<SentryTransaction>(), Arg.Any<SentryHint>()).Returns(new SentryTransaction("name", "operation"));
        _fixture.SentryOptions.AddTransactionProcessor(processor);

        var transaction = new SentryTransaction("name", "operation")
        {
            IsSampled = true,
            EndTimestamp = DateTimeOffset.Now // finished
        };

        // Act
        _fixture.GetSut().CaptureTransaction(transaction);

        // Assert
        processor.Received(1).Process(Arg.Any<SentryTransaction>(), Arg.Any<SentryHint>());
    }

    [Fact]
    public void CaptureTransaction_MultipleTransactionProcessors_EachReceivesThePreviousResult()
    {
        // Arrange
        var first = Substitute.For<ISentryTransactionProcessor>();
        var second = Substitute.For<ISentryTransactionProcessor>();
        var replacement = new SentryTransaction("replaced by first", "operation")
        {
            IsSampled = true,
            EndTimestamp = DateTimeOffset.Now
        };
        first.Process(Arg.Any<SentryTransaction>()).Returns(replacement);
        second.Process(Arg.Any<SentryTransaction>()).Returns(callInfo => callInfo.Arg<SentryTransaction>());
        _fixture.SentryOptions.AddTransactionProcessor(first);
        _fixture.SentryOptions.AddTransactionProcessor(second);

        var transaction = new SentryTransaction("original", "operation")
        {
            IsSampled = true,
            EndTimestamp = DateTimeOffset.Now
        };

        Envelope envelope = null;
        _fixture.BackgroundWorker.EnqueueEnvelope(Arg.Do<Envelope>(arg => envelope = arg)).Returns(true);

        // Act
        _fixture.GetSut().CaptureTransaction(transaction);

        // Assert
        second.Received(1).Process(replacement);
        envelope.Should().NotBeNull();
        var sent = envelope.Items.Select(i => i.Payload).OfType<JsonSerializable>()
            .Select(p => p.Source).OfType<SentryTransaction>().Single();
        sent.Name.Should().Be("replaced by first");
    }

    [Fact]
    public void CaptureTransaction_TransactionProcessor_ReceivesScopeAttachments()
    {
        // Arrange
        var transaction = new SentryTransaction("name", "operation")
        {
            IsSampled = true,
            EndTimestamp = DateTimeOffset.Now // finished
        };

        var processor = Substitute.For<ISentryTransactionProcessorWithHint>();
        SentryHint hint = null;
        processor.Process(
            Arg.Any<SentryTransaction>(),
            Arg.Do<SentryHint>(h => hint = h))
            .Returns(new SentryTransaction("name", "operation"));
        _fixture.SentryOptions.AddTransactionProcessor(processor);

        var attachments = new List<SentryAttachment> { AttachmentHelper.FakeAttachment("foo.txt") };
        var scope = new Scope(_fixture.SentryOptions);
        scope.AddAttachment(attachments[0]);

        // Act
        var client = _fixture.GetSut();
        client.CaptureTransaction(transaction, scope, null);

        // Assert
        hint.Should().NotBeNull();
        hint.Attachments.Should().Contain(attachments);
    }


    [Fact]
    public void CaptureTransaction_TransactionProcessorRejectsEvent_RecordDiscardedEvent()
    {
        // Arrange
        var processor = Substitute.For<ISentryTransactionProcessorWithHint>();
        processor.Process(Arg.Any<SentryTransaction>(), Arg.Any<SentryHint>()).Returns((SentryTransaction)null);
        _fixture.SentryOptions.AddTransactionProcessor(processor);

        var hub = Substitute.For<IHub>();
        var transaction = new TransactionTracer(hub, "test name", "test operation");
        transaction.StartChild("span1");
        transaction.StartChild("span2");
        transaction.EndTimestamp = DateTimeOffset.Now; // finished

        // Act
        _fixture.GetSut().CaptureTransaction(new SentryTransaction(transaction));

        // Assert
        var reason = DiscardReason.EventProcessor;
        _fixture.ClientReportRecorder.Received(1).RecordDiscardedEvent(reason, DataCategory.Transaction);
        // 1 for each span + one for the root transaction / span
        var expectedDroppedSpanCount = transaction.Spans.Count + 1;
        _fixture.ClientReportRecorder.Received(1).RecordDiscardedEvent(reason, DataCategory.Span, expectedDroppedSpanCount);
    }

    [Fact]
    public void CaptureTransaction_TransactionProcessorThrows_DropsTransactionAndRecordsDiscard()
    {
        // Arrange
        var processor = Substitute.For<ISentryTransactionProcessorWithHint>();
        processor.Process(Arg.Any<SentryTransaction>(), Arg.Any<SentryHint>()).Throws(new InvalidOperationException());
        _fixture.SentryOptions.AddTransactionProcessor(processor);

        var hub = Substitute.For<IHub>();
        var transaction = new TransactionTracer(hub, "test name", "test operation");
        transaction.StartChild("span1");
        transaction.StartChild("span2");
        transaction.EndTimestamp = DateTimeOffset.Now; // finished

        // Act
        _fixture.GetSut().CaptureTransaction(new SentryTransaction(transaction));

        // Assert
        _fixture.BackgroundWorker.DidNotReceive().EnqueueEnvelope(Arg.Any<Envelope>());
        var reason = DiscardReason.CallbackError;
        _fixture.ClientReportRecorder.Received(1).RecordDiscardedEvent(reason, DataCategory.Transaction);
        var expectedDroppedSpanCount = transaction.Spans.Count + 1;
        _fixture.ClientReportRecorder.Received(1).RecordDiscardedEvent(reason, DataCategory.Span, expectedDroppedSpanCount);
    }

    [Fact]
    public void CaptureTransaction_DelegateTransactionProcessorThrows_DropsTransactionAndRecordsDiscard()
    {
        // Arrange
        var scope = new Scope(_fixture.SentryOptions);
        scope.AddTransactionProcessor(_ => throw new InvalidOperationException());

        var tracer = new TransactionTracer(Substitute.For<IHub>(), "test name", "test operation")
        {
            EndTimestamp = DateTimeOffset.Now // finished
        };
        var transaction = new SentryTransaction(tracer) { IsSampled = true };

        // Act
        _fixture.GetSut().CaptureTransaction(transaction, scope, null);

        // Assert
        _ = _fixture.BackgroundWorker.DidNotReceive().EnqueueEnvelope(Arg.Any<Envelope>());
        _fixture.ClientReportRecorder.Received(1)
            .RecordDiscardedEvent(DiscardReason.CallbackError, DataCategory.Transaction);
        _fixture.ClientReportRecorder.Received(1)
            .RecordDiscardedEvent(DiscardReason.CallbackError, DataCategory.Span, transaction.Spans.Count + 1);
    }

    [Fact]
    public void CaptureTransaction_SdkTransactionProcessorThrows_SendsTransactionWithoutDiscard()
    {
        // Arrange
        var exception = new InvalidOperationException("processor failed");
        var sdkProcessor = Substitute.For<ISentryTransactionProcessor, ISdkProcessor>();
        sdkProcessor.Process(Arg.Any<SentryTransaction>()).Throws(exception);
        _fixture.SentryOptions.AddTransactionProcessor(sdkProcessor);
        _fixture.SentryOptions.AddDiagnosticLoggerSubstitute();

        var tracer = new TransactionTracer(Substitute.For<IHub>(), "test name", "test operation")
        {
            EndTimestamp = DateTimeOffset.Now // finished
        };
        var transaction = new SentryTransaction(tracer) { IsSampled = true };

        // Act
        _fixture.GetSut().CaptureTransaction(transaction);

        // Assert
        _ = _fixture.BackgroundWorker.Received(1).EnqueueEnvelope(Arg.Any<Envelope>());
        _fixture.ClientReportRecorder.DidNotReceive()
            .RecordDiscardedEvent(Arg.Any<DiscardReason>(), Arg.Any<DataCategory>(), Arg.Any<int>());
        _fixture.SentryOptions.ReceivedLogError(exception, "Transaction processor {0} threw an exception. Continuing with the remaining processors.");
    }

    [Fact]
    public void CaptureTransaction_BeforeSendTransactionThrows_DropsTransactionAndRecordsDiscard()
    {
        // Arrange
        var exception = new InvalidOperationException("callback failed");
        _fixture.SentryOptions.SetBeforeSendTransaction((_, _) => throw exception);
        _fixture.SentryOptions.AddDiagnosticLoggerSubstitute();

        var hub = Substitute.For<IHub>();
        var tracer = new TransactionTracer(hub, "test name", "test operation");
        tracer.StartChild("span1");
        tracer.StartChild("span2");
        tracer.EndTimestamp = DateTimeOffset.Now; // finished
        var transaction = new SentryTransaction(tracer) { IsSampled = true };

        // Act
        _fixture.GetSut().CaptureTransaction(transaction);

        // Assert
        _ = _fixture.BackgroundWorker.DidNotReceive().EnqueueEnvelope(Arg.Any<Envelope>());
        _fixture.ClientReportRecorder.Received(1)
            .RecordDiscardedEvent(DiscardReason.CallbackError, DataCategory.Transaction);
        _fixture.ClientReportRecorder.Received(1)
            .RecordDiscardedEvent(DiscardReason.CallbackError, DataCategory.Span, transaction.Spans.Count + 1);
        _fixture.SentryOptions.ReceivedLogError(exception, "The BeforeSendTransaction callback threw an exception. The transaction will be dropped.");
        transaction.Breadcrumbs.Should().BeEmpty();
    }

    [Fact]
    public void CaptureTransaction_BeforeSendTransaction_GetsHint()
    {
        SentryHint received = null;
        _fixture.SentryOptions.SetBeforeSendTransaction((tx, h) =>
        {
            received = h;
            return tx;
        });

        var transaction = new SentryTransaction("test name", "test operation")
        {
            IsSampled = true,
            EndTimestamp = DateTimeOffset.Now // finished
        };

        var sut = _fixture.GetSut();
        var hint = new SentryHint();
        sut.CaptureTransaction(transaction, null, hint);

        Assert.Same(hint, received);
    }

    [Fact]
    public void CaptureTransaction_BeforeSendTransaction_ModifyEvent()
    {
        SentryTransaction received = null;
        _fixture.SentryOptions.SetBeforeSendTransaction((tx, _) => received = tx);

        var transaction = new SentryTransaction("test name", "test operation")
        {
            IsSampled = true,
            EndTimestamp = DateTimeOffset.Now // finished
        };

        var sut = _fixture.GetSut();
        sut.CaptureTransaction(transaction);

        Assert.Same(transaction, received);
    }

    [Fact]
    public void CaptureTransaction_BeforeSendTransaction_replaced_transaction_captured()
    {
        SentryTransaction received = null;
        _fixture.SentryOptions.SetBeforeSendTransaction((_, _) =>
        {
            received = new SentryTransaction("name2", "operation2")
            {
                IsSampled = true,
                EndTimestamp = DateTimeOffset.Now,
                Description = "modified transaction"
            };

            return received;
        });

        var transaction = new SentryTransaction("name", "operation")
        {
            IsSampled = true,
            EndTimestamp = DateTimeOffset.Now // finished
        };

        Envelope captured = null;
        _fixture.BackgroundWorker.EnqueueEnvelope(Arg.Do<Envelope>(x => captured = x));

        var sut = _fixture.GetSut();
        sut.CaptureTransaction(transaction);

        Assert.NotSame(transaction, received);

        var capturedEnvelopedTransaction = captured.Items[0].Payload.As<JsonSerializable>().Source.As<SentryTransaction>();
        Assert.Same(received.Description, capturedEnvelopedTransaction.Description);
    }

    [Fact]
    public void CaptureTransaction_BeforeSendTransaction_SamplingNull_DropsEvent()
    {
        _fixture.SentryOptions.SampleRate = null;

        SentryTransaction received = null;
        _fixture.SentryOptions.SetBeforeSendTransaction((e, _) => received = e);

        var transaction = new SentryTransaction("test name", "test operation")
        {
            IsSampled = true,
            EndTimestamp = DateTimeOffset.Now // finished
        };

        var sut = _fixture.GetSut();

        sut.CaptureTransaction(transaction);

        Assert.Same(transaction, received);
    }

    [Fact]
    public void CaptureTransaction_BeforeSendTransaction_RejectEvent_RecordsDiscard()
    {
        // Arrange
        _fixture.SentryOptions.SetBeforeSendTransaction((_, _) => null);

        var sut = _fixture.GetSut();
        var hub = Substitute.For<IHub>();
        var transaction = new TransactionTracer(hub, "test name", "test operation");
        transaction.StartChild("span1");
        transaction.StartChild("span2");
        transaction.EndTimestamp = DateTimeOffset.Now; // finished

        // Act
        sut.CaptureTransaction(new SentryTransaction(transaction));

        _fixture.ClientReportRecorder.Received(1).RecordDiscardedEvent(DiscardReason.BeforeSend, DataCategory.Transaction);
        // 1 for each span + one for the root transaction / span
        var expectedDroppedSpanCount = transaction.Spans.Count + 1;
        _fixture.ClientReportRecorder.Received(1).RecordDiscardedEvent(DiscardReason.BeforeSend, DataCategory.Span, expectedDroppedSpanCount);
    }

    [Fact]
    public void CaptureCheckIn_CheckInHasReleaseAndEnvironment()
    {
        _fixture.SentryOptions.Release = "my-test-release";
        _fixture.SentryOptions.Environment = "my-test-environment";
        Envelope envelope = null;
        var sut = _fixture.GetSut();
        sut.Worker.EnqueueEnvelope(Arg.Do<Envelope>(e => envelope = e));

        sut.CaptureCheckIn("my-monitor", CheckInStatus.InProgress);

        var actualCheckIn = (SentryCheckIn)(envelope.Items[0].Payload as JsonSerializable)?.Source;
        Assert.NotNull(actualCheckIn);
        Assert.Equal(_fixture.SentryOptions.Release, actualCheckIn.Release);
        Assert.Equal(_fixture.SentryOptions.Environment, actualCheckIn.Environment);
    }

    [Fact]
    public void CaptureCheckIn_ScopeOverridesEnvironment_CheckInHasScopeEnvironment()
    {
        _fixture.SentryOptions.Environment = "default";
        var scope = new Scope(_fixture.SentryOptions) { Environment = "override" };
        Envelope envelope = null;
        var sut = _fixture.GetSut();
        sut.Worker.EnqueueEnvelope(Arg.Do<Envelope>(e => envelope = e));

        sut.CaptureCheckIn("my-monitor", CheckInStatus.InProgress, scope: scope);

        var actualCheckIn = (SentryCheckIn)(envelope.Items[0].Payload as JsonSerializable)?.Source;
        Assert.NotNull(actualCheckIn);
        Assert.Equal("override", actualCheckIn.Environment);
    }

    [Fact]
    public void CaptureCheckIn_DurationProvided_CheckInHasDuration()
    {
        Envelope envelope = null;
        var sut = _fixture.GetSut();
        sut.Worker.EnqueueEnvelope(Arg.Do<Envelope>(e => envelope = e));
        var duration = TimeSpan.FromSeconds(5);

        sut.CaptureCheckIn("my-monitor", CheckInStatus.InProgress, duration: duration);

        var actualCheckIn = (SentryCheckIn)(envelope.Items[0].Payload as JsonSerializable)?.Source;
        Assert.NotNull(actualCheckIn);
        Assert.Equal(duration, actualCheckIn.Duration);
    }

    [Fact]
    public void CaptureCheckIn_ScopeProvided_CheckInHasTraceIdFromScope()
    {
        var scope = new Scope(null, new SentryPropagationContext());
        Envelope envelope = null;
        var sut = _fixture.GetSut();
        sut.Worker.EnqueueEnvelope(Arg.Do<Envelope>(e => envelope = e));

        sut.CaptureCheckIn("my-monitor", CheckInStatus.InProgress, scope: scope);

        var actualCheckIn = (SentryCheckIn)(envelope.Items[0].Payload as JsonSerializable)?.Source;
        Assert.NotNull(actualCheckIn);
        Assert.Equal(scope.PropagationContext.TraceId, actualCheckIn.TraceId);
    }

    [Fact]
    public void CaptureCheckIn_ScopeHasSpan_CheckInHasTraceIdFromSpan()
    {
        var traceId = new SentryId();
        var transaction = Substitute.For<ITransactionTracer>();
        transaction.TraceId.Returns(traceId);
        var scope = new Scope(null, new SentryPropagationContext()) { Transaction = transaction };

        Envelope envelope = null;
        var sut = _fixture.GetSut();
        sut.Worker.EnqueueEnvelope(Arg.Do<Envelope>(e => envelope = e));

        sut.CaptureCheckIn("my-monitor", CheckInStatus.InProgress, scope: scope);

        var actualCheckIn = (SentryCheckIn)(envelope.Items[0].Payload as JsonSerializable)?.Source;
        Assert.NotNull(actualCheckIn);
        Assert.Equal(traceId, actualCheckIn.TraceId);
    }

    [Fact]
    public void CaptureCheckIn_CheckInOptionsProvided_CheckInHasOptions()
    {
        Envelope envelope = null;
        var sut = _fixture.GetSut();
        sut.Worker.EnqueueEnvelope(Arg.Do<Envelope>(e => envelope = e));

        var monitorOptions = new SentryMonitorOptions
        {
            CheckInMargin = TimeSpan.FromMinutes(1),
            MaxRuntime = TimeSpan.FromMinutes(1),
            FailureIssueThreshold = 1,
            RecoveryThreshold = 1,
            TimeZone = "America/Los_Angeles",
            Owner = "test-owner"
        };

        sut.CaptureCheckIn("my-monitor", CheckInStatus.InProgress, configureMonitorOptions: options =>
        {
            options.CheckInMargin = monitorOptions.CheckInMargin;
            options.MaxRuntime = monitorOptions.MaxRuntime;
            options.FailureIssueThreshold = monitorOptions.FailureIssueThreshold;
            options.RecoveryThreshold = monitorOptions.RecoveryThreshold;
            options.TimeZone = monitorOptions.TimeZone;
            options.Owner = monitorOptions.Owner;
        });

        var actualCheckIn = (SentryCheckIn)(envelope.Items[0].Payload as JsonSerializable)?.Source;
        Assert.NotNull(actualCheckIn);
        Assert.NotNull(actualCheckIn.MonitorOptions);
        Assert.Equal(actualCheckIn.MonitorOptions.CheckInMargin, monitorOptions.CheckInMargin);
        Assert.Equal(actualCheckIn.MonitorOptions.MaxRuntime, monitorOptions.MaxRuntime);
        Assert.Equal(actualCheckIn.MonitorOptions.FailureIssueThreshold, monitorOptions.FailureIssueThreshold);
        Assert.Equal(actualCheckIn.MonitorOptions.RecoveryThreshold, monitorOptions.RecoveryThreshold);
        Assert.Equal(actualCheckIn.MonitorOptions.TimeZone, monitorOptions.TimeZone);
        Assert.Equal(actualCheckIn.MonitorOptions.Owner, monitorOptions.Owner);
    }

    [Fact]
    public void CaptureCheckIn_IntervalSetMoreThanOnce_Throws()
    {
        Assert.Throws<ArgumentException>(() => _fixture.GetSut().CaptureCheckIn("my-monitor", CheckInStatus.InProgress,
            configureMonitorOptions: options =>
            {
                options.Interval(1, SentryMonitorInterval.Month);
                options.Interval(2, SentryMonitorInterval.Day);
            }));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a crontab")]
    [InlineData("* * a * *")]
    [InlineData("60 * * * *")]
    [InlineData("* 24 * * *")]
    [InlineData("* * 32 * *")]
    [InlineData("* * * 13 *")]
    [InlineData("* * * * 8")]
    public void CaptureCheckIn_InvalidCrontabSet_Throws(string crontab)
    {
        Assert.Throws<ArgumentException>(() => _fixture.GetSut().CaptureCheckIn("my-monitor", CheckInStatus.InProgress,
            configureMonitorOptions: options => options.Interval(crontab)));
    }

    [Fact]
    public void Dispose_Worker_FlushCalled()
    {
        var client = _fixture.GetSut();
        client.Dispose();
        _fixture.BackgroundWorker?.Received(1).FlushAsync(_fixture.SentryOptions.ShutdownTimeout);
    }

    [Fact]
    public void Dispose_MultipleCalls_WorkerFlushedTwice()
    {
        var sut = _fixture.GetSut();
        sut.Dispose();
        sut.Dispose();
        _fixture.BackgroundWorker?.Received(2).FlushAsync(_fixture.SentryOptions.ShutdownTimeout);
    }

    [Fact]
    public void IsEnabled_AlwaysTrue()
    {
        var sut = _fixture.GetSut();
        Assert.True(sut.IsEnabled);
    }

    [Fact]
    public void Ctor_NullSentryOptions_ThrowsArgumentNullException()
    {
        _fixture.SentryOptions = null;
        var ex = Assert.Throws<ArgumentNullException>(() => _fixture.GetSut());
        Assert.Equal("options", ex.ParamName);
    }

    [Fact]
    public async Task HttpOptionsCallback_InvokedConfigureClient_when_sending_envelope()
    {
        var invoked = false;
        _fixture.BackgroundWorker = null;
        _fixture.SentryOptions.Dsn = ValidDsn;
        _fixture.SentryOptions.ConfigureClient = _ => invoked = true;

        using (_fixture.GetSut())
        {
            await _fixture.SentryOptions.Transport!.SendEnvelopeAsync(new Envelope(new Dictionary<string, object>(), new List<EnvelopeItem>()));
            Assert.True(invoked);
        }
    }

    [Fact]
    public async Task CreateHttpClientHandler_InvokedConfigureHandler_when_sending_envelope()
    {
        var invoked = false;
        _fixture.BackgroundWorker = null;
        _fixture.SentryOptions.Dsn = ValidDsn;
        _fixture.SentryOptions.CreateHttpMessageHandler = () =>
        {
            invoked = true;
            return Substitute.For<HttpClientHandler>();
        };

        using (_fixture.GetSut())
        {
            await _fixture.SentryOptions.Transport!.SendEnvelopeAsync(new Envelope(new Dictionary<string, object>(), new List<EnvelopeItem>()));
            Assert.True(invoked);
        }
    }

    [Fact]
    public void Ctor_NullBackgroundWorker_ConcreteBackgroundWorker()
    {
        _fixture.SentryOptions.Dsn = ValidDsn;
        _fixture.SentryOptions.Transport = Substitute.For<ITransport>();

        using var sut = new SentryClient(_fixture.SentryOptions);
        _ = Assert.IsType<BackgroundWorker>(sut.Worker);
    }

    [Fact]
    public void Ctor_SetsTransportOnOptions()
    {
        _fixture.SentryOptions.Dsn = ValidDsn;

        using var sut = new SentryClient(_fixture.SentryOptions);

        _ = Assert.IsType<LazyHttpTransport>(_fixture.SentryOptions.Transport);
    }

    [Fact]
    public void Ctor_KeepsCustomTransportOnOptions()
    {
        _fixture.SentryOptions.Dsn = ValidDsn;
        _fixture.SentryOptions.Transport = new FakeTransport();

        using var sut = new SentryClient(_fixture.SentryOptions);

        _ = Assert.IsType<FakeTransport>(_fixture.SentryOptions.Transport);
    }

    [Fact]
    public void Ctor_WrapsCustomTransportWhenCachePathOnOptions()
    {
        _fixture.SentryOptions.Dsn = ValidDsn;
        _fixture.SentryOptions.Transport = new FakeTransport();
        using var cacheDirectory = new TempDirectory();
        _fixture.SentryOptions.CacheDirectoryPath = cacheDirectory.Path;

        using var sut = new SentryClient(_fixture.SentryOptions);

        var cachingTransport = Assert.IsType<CachingTransport>(_fixture.SentryOptions.Transport);
        _ = Assert.IsType<FakeTransport>(cachingTransport.InnerTransport);
    }

    [Fact]
    public void Ctor_CacheDirectoryCannotBeCreated_FallsBackToUncachedTransport()
    {
        var fileSystem = Substitute.For<IFileSystem>();
        fileSystem.CreateDirectory(Arg.Any<string>()).Returns(_ => throw new UnauthorizedAccessException("denied"));
        var transport = Substitute.For<ITransport>();
        _fixture.SentryOptions.CacheDirectoryPath = "/cache";
        _fixture.SentryOptions.FileSystem = fileSystem;
        _fixture.SentryOptions.Transport = transport;

        using var sut = new SentryClient(_fixture.SentryOptions);

        _fixture.SentryOptions.Transport.Should().BeSameAs(transport);
    }

    [Fact]
    public void CaptureEvent_Exception_ReportsError()
    {
        // Arrange
        var hub = _fixture.GetSut();

        // Act
        hub.CaptureEvent(new SentryEvent(new Exception()));

        // Assert
        _fixture.SessionManager.Received(1).ReportError();
    }

    [Fact]
    public void CaptureEvent_ActiveSessionAndUnhandledException_SessionEndedAsCrashed()
    {
        // Arrange
        var client = _fixture.GetSut();
        var exception = new Exception();
        exception.SetSentryMechanism("TestException", handled: false, terminal: true);

        // Act
        client.CaptureEvent(new SentryEvent(exception));
        // Assert
        _fixture.SessionManager.Received().EndSession(SessionEndStatus.Crashed);
    }

    [Fact]
    public void CaptureEvent_ActiveSessionAndNonTerminalUnhandledException_SessionMarkedAsUnhandled()
    {
        // Arrange
        var client = _fixture.GetSut();
        var exception = new Exception();
        exception.SetSentryMechanism("TestException", handled: false, terminal: false);

        // Act
        client.CaptureEvent(new SentryEvent(exception));

        // Assert
        _fixture.SessionManager.Received().MarkSessionAsUnhandled();
    }

    [Fact]
    public void CaptureException_Handled_ReportsError()
    {
        // Arrange
        var client = _fixture.GetSut();

        // Act
        client.CaptureException(new Exception(), handled: true);

        // Assert
        _fixture.SessionManager.Received(1).ReportError();
        _fixture.SessionManager.DidNotReceive().EndSession(SessionEndStatus.Crashed);
        _fixture.SessionManager.DidNotReceive().MarkSessionAsUnhandled();
    }

    [Fact]
    public void CaptureException_UnhandledNonTerminal_MarksSessionUnhandledWithoutEndingIt()
    {
        // Arrange
        var client = _fixture.GetSut();

        // Act
        client.CaptureException(new Exception(), handled: false, terminal: false);

        // Assert
        _fixture.SessionManager.Received(1).MarkSessionAsUnhandled();
        _fixture.SessionManager.DidNotReceive().EndSession(SessionEndStatus.Crashed);
    }

    [Fact]
    public void CaptureException_UnhandledTerminal_EndsSessionAsCrashed()
    {
        // Arrange
        var client = _fixture.GetSut();

        // Act
        client.CaptureException(new Exception(), handled: false, terminal: true);

        // Assert
        _fixture.SessionManager.Received(1).EndSession(SessionEndStatus.Crashed);
        _fixture.SessionManager.DidNotReceive().MarkSessionAsUnhandled();
    }

    [Fact]
    public void CaptureException_UnhandledWithoutTerminalArgument_DoesNotEndSessionAsCrashed()
    {
        // This is the behaviour change the terminal parameter exists for: a manual unhandled capture
        // must not dent the crash-free-sessions rate when nothing actually crashed.

        // Arrange
        var client = _fixture.GetSut();

        // Act
        client.CaptureException(new Exception(), handled: false);

        // Assert
        _fixture.SessionManager.Received(1).MarkSessionAsUnhandled();
        _fixture.SessionManager.DidNotReceive().EndSession(SessionEndStatus.Crashed);
    }

    private (SentryEvent Event, SentryPropagationContext PropagationContext) ReplayEventFixture(
        SentryId? activeReplayId, bool withException = true)
    {
        var activeSession = Substitute.For<IReplaySession>();
        activeSession.ActiveReplayId.Returns(activeReplayId);
        var propagationContext = new SentryPropagationContext();
        var @event = new SentryEvent
        {
            DynamicSamplingContext = propagationContext.GetOrCreateDynamicSamplingContext(_fixture.SentryOptions, activeSession)
        };
        if (withException)
        {
            @event.SentryExceptions = [new SentryException { Type = "InvalidOperationException", Value = "test" }];
        }

        return (@event, propagationContext);
    }

    private static object TraceHeader(Envelope envelope) => envelope.Header["trace"];

    [Fact]
    public void CaptureEvent_ReplaySessionCapturesReplay_SetsReplayIdOnEventOnly()
    {
        var capturedReplayId = SentryId.Create();
        var replaySession = Substitute.For<IReplaySession>();
        replaySession.CaptureReplay(Arg.Any<SentryEvent>()).Returns(capturedReplayId);
        _fixture.SentryOptions.ReplaySession = replaySession;
        var (@event, propagationContext) = ReplayEventFixture(activeReplayId: null);
        Envelope envelope = null;
        _fixture.BackgroundWorker.EnqueueEnvelope(Arg.Do<Envelope>(e => envelope = e));

        _ = _fixture.GetSut().CaptureEvent(@event);

        replaySession.Received(1).CaptureReplay(@event);
        var trace = TraceHeader(envelope).Should().BeAssignableTo<IReadOnlyDictionary<string, string>>().Subject;
        trace["replay_id"].Should().Be(capturedReplayId.ToString());
        propagationContext.DynamicSamplingContext!.Items.Should().NotContainKey("replay_id");
    }

    [Fact]
    public void CaptureEvent_ReplaySessionCapturesNoReplay_RemovesReplayIdFromEventOnly()
    {
        var activeReplayId = SentryId.Create();
        var replaySession = Substitute.For<IReplaySession>();
        replaySession.CaptureReplay(Arg.Any<SentryEvent>()).Returns((SentryId?)null);
        _fixture.SentryOptions.ReplaySession = replaySession;
        var (@event, propagationContext) = ReplayEventFixture(activeReplayId);
        Envelope envelope = null;
        _fixture.BackgroundWorker.EnqueueEnvelope(Arg.Do<Envelope>(e => envelope = e));

        _ = _fixture.GetSut().CaptureEvent(@event);

        replaySession.Received(1).CaptureReplay(@event);
        var trace = TraceHeader(envelope).Should().BeAssignableTo<IReadOnlyDictionary<string, string>>().Subject;
        trace.Should().NotContainKey("replay_id");
        trace["trace_id"].Should().Be(propagationContext.TraceId.ToString());
        propagationContext.DynamicSamplingContext!.Items["replay_id"].Should().Be(activeReplayId.ToString());
    }

    [Fact]
    public void CaptureEvent_ReplaySessionThrows_SendsEventWithoutChangingDsc()
    {
        var replaySession = Substitute.For<IReplaySession>();
        replaySession.CaptureReplay(Arg.Any<SentryEvent>()).Returns(_ => throw new InvalidOperationException("replay failed"));
        _fixture.SentryOptions.ReplaySession = replaySession;
        var (@event, propagationContext) = ReplayEventFixture(SentryId.Create());
        Envelope envelope = null;
        _fixture.BackgroundWorker.EnqueueEnvelope(Arg.Do<Envelope>(e => envelope = e));

        var id = _fixture.GetSut().CaptureEvent(@event);

        id.Should().Be(@event.EventId);
        envelope.Should().NotBeNull();
        @event.DynamicSamplingContext.Should().BeSameAs(propagationContext.DynamicSamplingContext);
    }

    [Fact]
    public void CaptureEvent_ReplaySessionCapturesEmptyId_RemovesReplayIdFromEventOnly()
    {
        var activeReplayId = SentryId.Create();
        var replaySession = Substitute.For<IReplaySession>();
        replaySession.CaptureReplay(Arg.Any<SentryEvent>()).Returns(SentryId.Empty);
        _fixture.SentryOptions.ReplaySession = replaySession;
        var (@event, propagationContext) = ReplayEventFixture(activeReplayId);
        Envelope envelope = null;
        _fixture.BackgroundWorker.EnqueueEnvelope(Arg.Do<Envelope>(e => envelope = e));

        _ = _fixture.GetSut().CaptureEvent(@event);

        var trace = TraceHeader(envelope).Should().BeAssignableTo<IReadOnlyDictionary<string, string>>().Subject;
        trace.Should().NotContainKey("replay_id");
        propagationContext.DynamicSamplingContext!.Items["replay_id"].Should().Be(activeReplayId.ToString());
    }

    [Fact]
    public void CaptureEvent_ReplaySessionWithoutException_DoesNotCaptureReplay()
    {
        var activeReplayId = SentryId.Create();
        var replaySession = Substitute.For<IReplaySession>();
        replaySession.ActiveReplayId.Returns(activeReplayId);
        _fixture.SentryOptions.ReplaySession = replaySession;
        var (@event, propagationContext) = ReplayEventFixture(activeReplayId, withException: false);

        _ = _fixture.GetSut().CaptureEvent(@event);

        replaySession.DidNotReceive().CaptureReplay(Arg.Any<SentryEvent>());
        @event.DynamicSamplingContext.Should().BeSameAs(propagationContext.DynamicSamplingContext);
    }

    [Fact]
    public void CaptureEvent_ReplaySessionWithoutException_SetsActiveReplayIdOnEventOnly()
    {
        var activeReplayId = SentryId.Create();
        var replaySession = Substitute.For<IReplaySession>();
        replaySession.ActiveReplayId.Returns(activeReplayId);
        _fixture.SentryOptions.ReplaySession = replaySession;
        var (@event, propagationContext) = ReplayEventFixture(SentryId.Create(), withException: false);
        var staleReplayId = propagationContext.DynamicSamplingContext!.Items["replay_id"];
        Envelope envelope = null;
        _fixture.BackgroundWorker.EnqueueEnvelope(Arg.Do<Envelope>(e => envelope = e));

        _ = _fixture.GetSut().CaptureEvent(@event);

        var trace = TraceHeader(envelope).Should().BeAssignableTo<IReadOnlyDictionary<string, string>>().Subject;
        trace["replay_id"].Should().Be(activeReplayId.ToString());
        propagationContext.DynamicSamplingContext!.Items["replay_id"].Should().Be(staleReplayId);
    }

    [Fact]
    public void CaptureEvent_ReplaySessionWithoutExceptionNoActiveReplay_RemovesStaleReplayIdFromEventOnly()
    {
        var replaySession = Substitute.For<IReplaySession>();
        replaySession.ActiveReplayId.Returns((SentryId?)null);
        _fixture.SentryOptions.ReplaySession = replaySession;
        var (@event, propagationContext) = ReplayEventFixture(SentryId.Create(), withException: false);
        var staleReplayId = propagationContext.DynamicSamplingContext!.Items["replay_id"];
        Envelope envelope = null;
        _fixture.BackgroundWorker.EnqueueEnvelope(Arg.Do<Envelope>(e => envelope = e));

        _ = _fixture.GetSut().CaptureEvent(@event);

        var trace = TraceHeader(envelope).Should().BeAssignableTo<IReadOnlyDictionary<string, string>>().Subject;
        trace.Should().NotContainKey("replay_id");
        propagationContext.DynamicSamplingContext!.Items["replay_id"].Should().Be(staleReplayId);
    }

    [Fact]
    public void CaptureEvent_ReplaySessionEventDroppedByBeforeSend_DoesNotCaptureReplay()
    {
        var replaySession = Substitute.For<IReplaySession>();
        _fixture.SentryOptions.ReplaySession = replaySession;
        _fixture.SentryOptions.SetBeforeSend((_, _) => null);
        var (@event, _) = ReplayEventFixture(activeReplayId: null);

        _ = _fixture.GetSut().CaptureEvent(@event);

        replaySession.DidNotReceive().CaptureReplay(Arg.Any<SentryEvent>());
    }

    [Fact]
    public void CaptureEvent_ReplaySessionEventSampledOut_DoesNotCaptureReplay()
    {
        var replaySession = Substitute.For<IReplaySession>();
        _fixture.SentryOptions.ReplaySession = replaySession;
        _fixture.SentryOptions.SampleRate = float.Epsilon;
        var (@event, _) = ReplayEventFixture(activeReplayId: null);

        _ = _fixture.GetSut().CaptureEvent(@event);

        replaySession.DidNotReceive().CaptureReplay(Arg.Any<SentryEvent>());
    }

    private (Scope Scope, TransactionTracer Transaction) ReplayTransactionFixture(SentryId? transactionReplayId)
    {
        var activeSession = Substitute.For<IReplaySession>();
        activeSession.ActiveReplayId.Returns(transactionReplayId);
        var transaction = new TransactionTracer(Substitute.For<IHub>(), "name", "operation")
        {
            DynamicSamplingContext = new SentryPropagationContext().GetOrCreateDynamicSamplingContext(_fixture.SentryOptions, activeSession)
        };
        var scope = new Scope(_fixture.SentryOptions) { Transaction = transaction };
        return (scope, transaction);
    }

    [Fact]
    public void CaptureEvent_ReplaySessionCapturesReplayInTransaction_SetsReplayIdOnTransactionCopy()
    {
        var capturedReplayId = SentryId.Create();
        var replaySession = Substitute.For<IReplaySession>();
        replaySession.CaptureReplay(Arg.Any<SentryEvent>()).Returns(capturedReplayId);
        _fixture.SentryOptions.ReplaySession = replaySession;
        var (scope, transaction) = ReplayTransactionFixture(transactionReplayId: null);
        var originalDsc = transaction.DynamicSamplingContext;
        var (@event, _) = ReplayEventFixture(activeReplayId: null);

        _ = _fixture.GetSut().CaptureEvent(@event, scope);

        transaction.DynamicSamplingContext.Should().NotBeSameAs(originalDsc);
        transaction.DynamicSamplingContext!.Items["replay_id"].Should().Be(capturedReplayId.ToString());
        originalDsc!.Items.Should().NotContainKey("replay_id");
    }

    [Fact]
    public void CaptureEvent_ReplaySessionCapturesReplayInUnsampledTransaction_SetsReplayIdOnTransactionCopy()
    {
        var capturedReplayId = SentryId.Create();
        var replaySession = Substitute.For<IReplaySession>();
        replaySession.CaptureReplay(Arg.Any<SentryEvent>()).Returns(capturedReplayId);
        _fixture.SentryOptions.ReplaySession = replaySession;
        var inactiveSession = Substitute.For<IReplaySession>();
        inactiveSession.ActiveReplayId.Returns((SentryId?)null);
        var originalDsc = new SentryPropagationContext().GetOrCreateDynamicSamplingContext(_fixture.SentryOptions, inactiveSession);
        var transaction = new UnsampledTransaction(Substitute.For<IHub>(), new TransactionContext("name", "operation"))
        {
            DynamicSamplingContext = originalDsc
        };
        var scope = new Scope(_fixture.SentryOptions) { Transaction = transaction };
        var (@event, _) = ReplayEventFixture(activeReplayId: null);

        _ = _fixture.GetSut().CaptureEvent(@event, scope);

        transaction.DynamicSamplingContext.Should().NotBeSameAs(originalDsc);
        transaction.DynamicSamplingContext!.Items["replay_id"].Should().Be(capturedReplayId.ToString());
        originalDsc.Items.Should().NotContainKey("replay_id");
    }

    [Fact]
    public void CaptureEvent_ReplaySessionCapturesReplayInTransactionWithReplayId_KeepsTransactionDsc()
    {
        var replaySession = Substitute.For<IReplaySession>();
        replaySession.CaptureReplay(Arg.Any<SentryEvent>()).Returns(SentryId.Create());
        _fixture.SentryOptions.ReplaySession = replaySession;
        var transactionReplayId = SentryId.Create();
        var (scope, transaction) = ReplayTransactionFixture(transactionReplayId);
        var originalDsc = transaction.DynamicSamplingContext;
        var (@event, _) = ReplayEventFixture(activeReplayId: null);

        _ = _fixture.GetSut().CaptureEvent(@event, scope);

        transaction.DynamicSamplingContext.Should().BeSameAs(originalDsc);
        originalDsc!.Items["replay_id"].Should().Be(transactionReplayId.ToString());
    }

    [Fact]
    public void CaptureEvent_ReplaySessionWithoutExceptionInTransaction_KeepsTransactionDsc()
    {
        var replaySession = Substitute.For<IReplaySession>();
        replaySession.ActiveReplayId.Returns(SentryId.Create());
        _fixture.SentryOptions.ReplaySession = replaySession;
        var (scope, transaction) = ReplayTransactionFixture(transactionReplayId: null);
        var originalDsc = transaction.DynamicSamplingContext;
        var (@event, _) = ReplayEventFixture(activeReplayId: null, withException: false);

        _ = _fixture.GetSut().CaptureEvent(@event, scope);

        transaction.DynamicSamplingContext.Should().BeSameAs(originalDsc);
        originalDsc!.Items.Should().NotContainKey("replay_id");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CaptureEvent_ReplaySessionCapturesNoReplayInTransaction_KeepsTransactionDsc(bool capturesEmptyId)
    {
        var replaySession = Substitute.For<IReplaySession>();
        replaySession.CaptureReplay(Arg.Any<SentryEvent>()).Returns(capturesEmptyId ? SentryId.Empty : null);
        _fixture.SentryOptions.ReplaySession = replaySession;
        var (scope, transaction) = ReplayTransactionFixture(transactionReplayId: null);
        var originalDsc = transaction.DynamicSamplingContext;
        var (@event, _) = ReplayEventFixture(activeReplayId: null);

        _ = _fixture.GetSut().CaptureEvent(@event, scope);

        transaction.DynamicSamplingContext.Should().BeSameAs(originalDsc);
        originalDsc!.Items.Should().NotContainKey("replay_id");
    }

    [Fact]
    public void CaptureEvent_ReplaySessionCapturesReplayInFrozenTransaction_KeepsEmptyTransactionDsc()
    {
        var replaySession = Substitute.For<IReplaySession>();
        replaySession.CaptureReplay(Arg.Any<SentryEvent>()).Returns(SentryId.Create());
        _fixture.SentryOptions.ReplaySession = replaySession;
        var frozenDsc = DynamicSamplingContext.Empty();
        var transaction = new TransactionTracer(Substitute.For<IHub>(), "name", "operation") { DynamicSamplingContext = frozenDsc };
        var scope = new Scope(_fixture.SentryOptions) { Transaction = transaction };
        var (@event, _) = ReplayEventFixture(activeReplayId: null);

        _ = _fixture.GetSut().CaptureEvent(@event, scope);

        transaction.DynamicSamplingContext.Should().BeSameAs(frozenDsc);
        frozenDsc.IsEmpty.Should().BeTrue();
    }

    [Fact]
    public void CaptureEvent_ReplaySessionCapturesReplayForEventWithEmptyDsc_SendsNoReplayId()
    {
        var replaySession = Substitute.For<IReplaySession>();
        replaySession.CaptureReplay(Arg.Any<SentryEvent>()).Returns(SentryId.Create());
        _fixture.SentryOptions.ReplaySession = replaySession;
        var frozenDsc = DynamicSamplingContext.Empty();
        var (@event, _) = ReplayEventFixture(activeReplayId: null);
        @event.DynamicSamplingContext = frozenDsc;
        Envelope envelope = null;
        _fixture.BackgroundWorker.EnqueueEnvelope(Arg.Do<Envelope>(e => envelope = e));

        _ = _fixture.GetSut().CaptureEvent(@event);

        var trace = TraceHeader(envelope).Should().BeAssignableTo<IReadOnlyDictionary<string, string>>().Subject;
        trace.Should().NotContainKey("replay_id");
        @event.DynamicSamplingContext.Should().BeSameAs(frozenDsc);
    }

#if !__ANDROID__ && !__IOS__
    [Fact]
    public void CaptureEvent_NoReplaySession_KeepsEventDsc()
    {
        var (@event, propagationContext) = ReplayEventFixture(SentryId.Create());

        _ = _fixture.GetSut().CaptureEvent(@event);

        @event.DynamicSamplingContext.Should().BeSameAs(propagationContext.DynamicSamplingContext);
    }
#else
    [Fact]
    public void CaptureEvent_NoReplaySessionNoNativeReplay_RemovesReplayIdFromEventOnly()
    {
        var staleReplayId = SentryId.Create();
        var (@event, propagationContext) = ReplayEventFixture(staleReplayId);
        Envelope envelope = null;
        _fixture.BackgroundWorker.EnqueueEnvelope(Arg.Do<Envelope>(e => envelope = e));

        _ = _fixture.GetSut().CaptureEvent(@event);

        var trace = TraceHeader(envelope).Should().BeAssignableTo<IReadOnlyDictionary<string, string>>().Subject;
        trace.Should().NotContainKey("replay_id");
        propagationContext.DynamicSamplingContext!.Items["replay_id"].Should().Be(staleReplayId.ToString());
    }
#endif

#if PLATFORM_NEUTRAL
    [Fact]
    public void CaptureEvent_TerminalException_LaunchesCrashReporter()
    {
        // Arrange
        var started = new List<ProcessStartInfo>();
        var client = GetSutWithCrashReporter(started.Add);
        var exception = new Exception();
        exception.SetSentryMechanism("TestException", handled: false, terminal: true);

        // Act
        client.CaptureEvent(new SentryEvent(exception));

        // Assert
        started.Should().ContainSingle();
        _ = _fixture.BackgroundWorker.DidNotReceive().EnqueueEnvelope(Arg.Any<Envelope>());
    }

    [Fact]
    public void CaptureEvent_UnhandledException_DoesNotLaunchCrashReporter()
    {
        // Arrange
        var started = new List<ProcessStartInfo>();
        var client = GetSutWithCrashReporter(started.Add);
        var exception = new Exception();
        exception.SetSentryMechanism("TestException", handled: false);

        // Act
        client.CaptureEvent(new SentryEvent(exception));

        // Assert
        started.Should().BeEmpty();
        _ = _fixture.BackgroundWorker.Received(1).EnqueueEnvelope(Arg.Any<Envelope>());
    }

    [Fact]
    public void CaptureEvent_CrashReporterFails_SendsEnvelope()
    {
        // Arrange
        var client = GetSutWithCrashReporter(_ => throw new InvalidOperationException());
        var exception = new Exception();
        exception.SetSentryMechanism("TestException", handled: false, terminal: true);

        // Act
        client.CaptureEvent(new SentryEvent(exception));

        // Assert
        _ = _fixture.BackgroundWorker.Received(1).EnqueueEnvelope(Arg.Any<Envelope>());
    }

    private SentryClient GetSutWithCrashReporter(Action<ProcessStartInfo> startProcess)
    {
        var fileSystem = new FakeFileSystem();
        var crashReporterPath = Path.Combine(Path.GetTempPath(), "crash-reporter");
        fileSystem.CreateDirectory(Path.GetTempPath());
        fileSystem.WriteAllTextToFile(crashReporterPath, "");
        _fixture.SentryOptions.FileSystem = fileSystem;
        _fixture.SentryOptions.CrashReporterPath = crashReporterPath;

        var client = _fixture.GetSut();
        client.CrashReporter = new CrashReporter(_fixture.SentryOptions, startProcess);
        return client;
    }
#endif
}
