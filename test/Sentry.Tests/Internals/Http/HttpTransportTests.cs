using Sentry.Http;
using Sentry.Internal.Http;
using Sentry.Tests.Helpers;

namespace Sentry.Tests.Internals.Http;

public partial class HttpTransportTests
{
    private readonly IDiagnosticLogger _testOutputLogger;
    private readonly ISystemClock _fakeClock;

    public HttpTransportTests(ITestOutputHelper output)
    {
        _testOutputLogger = new TestOutputDiagnosticLogger(output);

        _fakeClock = new MockClock(DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task SendEnvelopeAsync_CancellationToken_PassedToClient()
    {
        // Arrange
        using var source = new CancellationTokenSource();
        await source.CancelAsync();
        var token = source.Token;

        var httpHandler = Substitute.For<MockableHttpMessageHandler>();

        httpHandler.VerifiableSendAsync(Arg.Any<HttpRequestMessage>(), Arg.Any<CancellationToken>())
            .Returns(_ => SentryResponses.GetOkResponse());

        var httpTransport = new HttpTransport(
            new SentryOptions { Dsn = ValidDsn },
            new HttpClient(httpHandler));

        var envelope = Envelope.FromEvent(
            new SentryEvent(eventId: SentryResponses.ResponseId));

        // Act
        try
        {
            await httpTransport.SendEnvelopeAsync(envelope, token);
        }
        catch (TaskCanceledException)
        {
            // Swallow this
        }

        // Assert
        await httpHandler
            .Received(1)
            .VerifiableSendAsync(Arg.Any<HttpRequestMessage>(), Arg.Is<CancellationToken>(c => c.IsCancellationRequested));
    }

    [Fact]
    public async Task SendEnvelopeAsync_ResponseNotOkWithJsonMessage_LogsError()
    {
        // Arrange
        const HttpStatusCode expectedCode = HttpStatusCode.BadGateway;
        const string expectedMessage = "Bad Gateway!";
        var expectedCauses = new[] { "invalid file", "wrong arguments" };
        var expectedCausesFormatted = string.Join(", ", expectedCauses);

        var httpHandler = Substitute.For<MockableHttpMessageHandler>();

        httpHandler.VerifiableSendAsync(Arg.Any<HttpRequestMessage>(), Arg.Any<CancellationToken>())
            .Returns(_ => SentryResponses.GetJsonErrorResponse(expectedCode, expectedMessage, expectedCauses));

        var logger = new InMemoryDiagnosticLogger();

        var httpTransport = new HttpTransport(
            new SentryOptions
            {
                Dsn = ValidDsn,
                Debug = true,
                DiagnosticLogger = logger
            },
            new HttpClient(httpHandler));

        var envelope = Envelope.FromEvent(new SentryEvent());

        // Act
        await httpTransport.SendEnvelopeAsync(envelope);

        // Assert
        logger.Entries.Any(e =>
            e.Level == SentryLevel.Error &&
            e.Message == "{0}: Sentry rejected the envelope '{1}'. Status code: {2}. Error detail: {3}. Error causes: {4}." &&
            e.Exception == null &&
            e.Args[0].ToString() == "HttpTransport" &&
            e.Args[1].ToString() == envelope.TryGetEventId().ToString() &&
            e.Args[2].ToString() == expectedCode.ToString() &&
            e.Args[3].ToString() == expectedMessage &&
            e.Args[4].ToString() == expectedCausesFormatted
        ).Should().BeTrue();
    }

    [Fact]
    public async Task SendEnvelopeAsync_ResponseRequestEntityTooLargeWithPathDefined_StoresFile()
    {
        // Arrange
        var httpHandler = Substitute.For<MockableHttpMessageHandler>();

        httpHandler.VerifiableSendAsync(Arg.Any<HttpRequestMessage>(), Arg.Any<CancellationToken>())
            .Returns(_ => SentryResponses.GetJsonErrorResponse(HttpStatusCode.RequestEntityTooLarge, ""));

        var logger = new InMemoryDiagnosticLogger();

        var options = new SentryOptions
        {
            Dsn = ValidDsn,
            Debug = true,
            DiagnosticLogger = logger
        };

        var path = Path.GetTempPath();
        const string expectedEnvVar = "SENTRY_KEEP_LARGE_ENVELOPE_PATH";
        options.FakeSettings().EnvironmentVariables[expectedEnvVar] = path;

        var httpTransport = new HttpTransport(
            options,
            new HttpClient(httpHandler));

        var envelope = Envelope.FromEvent(new SentryEvent());

        // Act
        await httpTransport.SendEnvelopeAsync(envelope);

        // Assert
        logger.Entries.Any(e =>
                e.Level == SentryLevel.Debug &&
                e.Message == "{0}: Environment variable '{1}' set. Writing envelope to {2}" &&
                e.Exception == null &&
                e.Args[0].ToString() == "HttpTransport" &&
                e.Args[1].ToString() == expectedEnvVar &&
                e.Args[2].ToString() == path)
            .Should()
            .BeTrue();

        var fileStoredLogEntry = logger.Entries.FirstOrDefault(e =>
            e.Level == SentryLevel.Info &&
            e.Message == "{0}: Envelope's {1} bytes written to: {2}");

        Assert.NotNull(fileStoredLogEntry);
        var expectedFile = new FileInfo(fileStoredLogEntry.Args[2].ToString()!);
        Assert.True(expectedFile.Exists);
        try
        {
            Assert.Null(fileStoredLogEntry.Exception);
            // // Path is based on the provided path:
            Assert.Contains(path, fileStoredLogEntry.Args[2] as string);
            // // Path contains the envelope id in its name:
            Assert.Contains(envelope.TryGetEventId().ToString(), fileStoredLogEntry.Args[2] as string);
            Assert.Equal(expectedFile.Length, (long)fileStoredLogEntry.Args[1]);
        }
        finally
        {
            // It's in the temp folder but just to keep things tidy:
            expectedFile.Delete();
        }
    }

    [Fact]
    public async Task SendEnvelopeAsync_ResponseRequestEntityTooLargeWithoutPathDefined_DoesNotStoreFile()
    {
        // Arrange
        var httpHandler = Substitute.For<MockableHttpMessageHandler>();

        httpHandler.VerifiableSendAsync(Arg.Any<HttpRequestMessage>(), Arg.Any<CancellationToken>())
            .Returns(_ => SentryResponses.GetJsonErrorResponse(HttpStatusCode.RequestEntityTooLarge, ""));

        var logger = new InMemoryDiagnosticLogger();

        var options = new SentryOptions
        {
            Dsn = ValidDsn,
            Debug = true,
            DiagnosticLogger = logger
        };

        const string expectedEnvVar = "SENTRY_KEEP_LARGE_ENVELOPE_PATH";
        options.FakeSettings().EnvironmentVariables[expectedEnvVar] = null; // explicitly for this test

        var httpTransport = new HttpTransport(
            options,
            new HttpClient(httpHandler));

        // Act
        await httpTransport.SendEnvelopeAsync(Envelope.FromEvent(new SentryEvent()));

        // Assert
        logger.Entries.Any(e => e.Message == "Environment variable '{0}' set. Writing envelope to {1}")
            .Should()
            .BeFalse();

        logger.Entries.Any(e => e.Message == "Envelope's {0} bytes written to: {1}")
            .Should()
            .BeFalse();
    }

    [Fact]
    public async Task SendEnvelopeAsync_ResponseNotOkWithStringMessage_LogsError()
    {
        // Arrange
        const HttpStatusCode expectedCode = HttpStatusCode.InternalServerError;
        const string expectedMessage = "500 Internal Server Error";

        var httpHandler = Substitute.For<MockableHttpMessageHandler>();

        _ = httpHandler.VerifiableSendAsync(Arg.Any<HttpRequestMessage>(), Arg.Any<CancellationToken>())
            .Returns(_ => SentryResponses.GetTextErrorResponse(expectedCode, expectedMessage));

        var logger = new InMemoryDiagnosticLogger();

        var httpTransport = new HttpTransport(
            new SentryOptions
            {
                Dsn = ValidDsn,
                Debug = true,
                DiagnosticLogger = logger
            },
            new HttpClient(httpHandler));

        var envelope = Envelope.FromEvent(new SentryEvent());

        // Act
        await httpTransport.SendEnvelopeAsync(envelope);

        // Assert
        _ = logger.Entries.Any(e =>
            e.Level == SentryLevel.Error &&
            e.Message == "{0}: Sentry rejected the envelope '{1}'. Status code: {2}. Error detail: {3}." &&
            e.Exception == null &&
            e.Args[0].ToString() == "HttpTransport" &&
            e.Args[1].ToString() == envelope.TryGetEventId().ToString() &&
            e.Args[2].ToString() == expectedCode.ToString() &&
            e.Args[3].ToString() == expectedMessage
        ).Should().BeTrue();
    }

    [Fact]
    public async Task SendEnvelopeAsync_ResponseNotOkNoMessage_LogsError()
    {
        // Arrange
        const HttpStatusCode expectedCode = HttpStatusCode.BadGateway;

        var httpHandler = Substitute.For<MockableHttpMessageHandler>();

        httpHandler.VerifiableSendAsync(Arg.Any<HttpRequestMessage>(), Arg.Any<CancellationToken>())
            .Returns(_ => SentryResponses.GetJsonErrorResponse(expectedCode, null));

        var logger = new InMemoryDiagnosticLogger();

        var httpTransport = new HttpTransport(
            new SentryOptions
            {
                Dsn = ValidDsn,
                Debug = true,
                DiagnosticLogger = logger
            },
            new HttpClient(httpHandler));

        var envelope = Envelope.FromEvent(new SentryEvent());

        // Act
        await httpTransport.SendEnvelopeAsync(envelope);

        // Assert
        logger.Entries.Any(e =>
            e.Level == SentryLevel.Error &&
            e.Message == "{0}: Sentry rejected the envelope '{1}'. Status code: {2}. Error detail: {3}. Error causes: {4}." &&
            e.Exception == null &&
            e.Args[0].ToString() == "HttpTransport" &&
            e.Args[1].ToString() == envelope.TryGetEventId().ToString() &&
            e.Args[2].ToString() == expectedCode.ToString() &&
            e.Args[3].ToString() == HttpTransportBase.DefaultErrorMessage &&
            e.Args[4].ToString() == string.Empty

        ).Should().BeTrue();
    }

    [Theory]
    [InlineData("2700:metric_bucket:organization:quota_exceeded:custom", true)] // Default namespace... we back off
    [InlineData("2700:metric_bucket:organization:quota_exceeded", true)] // No namespace... we back off
    [InlineData("2700:metric_bucket:organization:", true)] // Empty namespace... we back off
    [InlineData("2700:metric_bucket:organization:quota_exceeded:foo", false)] // Specific namespace... we don't back off for these yet
    public async Task SendEnvelopeAsync_ItemRateLimit_DropsItem(string metricNamespace, bool shouldDropMetricEnvelope)
    {
        // Arrange
        using var httpHandler = new RecordingHttpMessageHandler(
            new FakeHttpMessageHandler(
                () => SentryResponses.GetRateLimitResponse($"1234:error, 897:transaction, {metricNamespace}")
            ));

        var httpTransport = new HttpTransport(
            new SentryOptions
            {
                Dsn = ValidDsn,
                DiagnosticLogger = _testOutputLogger,
                SendClientReports = false,
                Debug = true
            },
            new HttpClient(httpHandler),
            null,
            clock: _fakeClock);

        // First request always goes through
        await httpTransport.SendEnvelopeAsync(Envelope.FromEvent(new SentryEvent()));

        var envelope = new Envelope(
            new Dictionary<string, object>(),
            new[]
            {
                // Should be dropped
                new EnvelopeItem(
                    new Dictionary<string, object> {["type"] = EnvelopeItem.TypeValueEvent},
                    new EmptySerializable()),
                new EnvelopeItem(
                    new Dictionary<string, object> {["type"] = EnvelopeItem.TypeValueEvent},
                    new EmptySerializable()),
                new EnvelopeItem(
                    new Dictionary<string, object> {["type"] = EnvelopeItem.TypeValueTransaction},
                    new EmptySerializable()),

                // Should stay
                new EnvelopeItem(
                    new Dictionary<string, object> {["type"] = "other"},
                    new EmptySerializable()),

                // Dropped if metricNamespace is "custom" or empty
                new EnvelopeItem(
                    new Dictionary<string, object> {["type"] = EnvelopeItem.TypeValueMetric},
                    new EmptySerializable()),
            });

        var expectedItems = new List<EnvelopeItem>
        {
            new EnvelopeItem(
                new Dictionary<string, object> {["type"] = "other"},
                new EmptySerializable())
        };
        if (!shouldDropMetricEnvelope)
        {
            expectedItems.Add(
                new EnvelopeItem(
                    new Dictionary<string, object> { ["type"] = EnvelopeItem.TypeValueMetric },
                    new EmptySerializable()));
        }
        var expectedEnvelope = new Envelope(
            new Dictionary<string, object>(),
            expectedItems
        );

        var expectedEnvelopeSerialized = await expectedEnvelope.SerializeToStringAsync(_testOutputLogger, _fakeClock);

        // Act
        await httpTransport.SendEnvelopeAsync(envelope);

        var lastRequest = httpHandler.GetRequests().Last();
        var actualEnvelopeSerialized = await lastRequest.Content!.ReadAsStringAsync();

        // Assert
        actualEnvelopeSerialized.Should().BeEquivalentTo(expectedEnvelopeSerialized);
    }

    [Fact]
    public async Task SendEnvelopeAsync_RateLimited_CountsDiscardedEventsCorrectly()
    {
        // Arrange
        using var httpHandler = new RecordingHttpMessageHandler(
            new FakeHttpMessageHandler(
                () => SentryResponses.GetRateLimitResponse("1234:error, 897:transaction")
            ));

        var options = new SentryOptions
        {
            Dsn = ValidDsn,
            DiagnosticLogger = _testOutputLogger,
            SendClientReports = true,
            Debug = true
        };

        var recorder = new ClientReportRecorder(options, _fakeClock);
        options.ClientReportRecorder = recorder;

        var httpTransport = new HttpTransport(
            options,
            new HttpClient(httpHandler),
            null,
            clock: _fakeClock
        );

        // First request always goes through
        await httpTransport.SendEnvelopeAsync(Envelope.FromEvent(new SentryEvent()));

        var envelope = new Envelope(
            new Dictionary<string, object>(),
            new[]
            {
                // Should be dropped
                new EnvelopeItem(
                    new Dictionary<string, object> {["type"] = "event"},
                    new EmptySerializable()),
                new EnvelopeItem(
                    new Dictionary<string, object> {["type"] = "event"},
                    new EmptySerializable()),
                new EnvelopeItem(
                    new Dictionary<string, object> {["type"] = "transaction"},
                    new EmptySerializable()),

                // Should stay
                new EnvelopeItem(
                    new Dictionary<string, object> {["type"] = "other"},
                    new EmptySerializable())
            });

        // The client report should contain rate limit discards only.
        var expectedClientReport =
            new ClientReport(_fakeClock.GetUtcNow(),
                new Dictionary<DiscardReasonWithCategory, int>
                {
                    {DiscardReason.RateLimitBackoff.WithCategory(DataCategory.Error), 2},
                    {DiscardReason.RateLimitBackoff.WithCategory(DataCategory.Transaction), 1}
                });

        var expectedEnvelope = new Envelope(
            new Dictionary<string, object>(),
            new[]
            {
                new EnvelopeItem(
                    new Dictionary<string, object> {["type"] = "other"},
                    new EmptySerializable()),
                EnvelopeItem.FromClientReport(expectedClientReport)
            });

        var expectedEnvelopeSerialized = await expectedEnvelope.SerializeToStringAsync(_testOutputLogger, _fakeClock);

        // Act
        await httpTransport.SendEnvelopeAsync(envelope);

        var lastRequest = httpHandler.GetRequests().Last();
        var actualEnvelopeSerialized = await lastRequest.Content!.ReadAsStringAsync();

        // Assert
        actualEnvelopeSerialized.Should().BeEquivalentTo(expectedEnvelopeSerialized);
    }

    [Fact]
    public async Task SendEnvelopeAsync_Fails_RestoresDiscardedEventCounts()
    {
        // Arrange
        using var httpHandler = new RecordingHttpMessageHandler(
            new FakeHttpMessageHandler(
                () => new HttpResponseMessage(HttpStatusCode.InternalServerError)));

        var options = new SentryOptions
        {
            Dsn = ValidDsn,
            DiagnosticLogger = _testOutputLogger,
            SendClientReports = true,
            Debug = true
        };

        var httpTransport = new HttpTransport(options, new HttpClient(httpHandler));

        // some arbitrary discarded events ahead of time
        var recorder = (ClientReportRecorder)options.ClientReportRecorder;
        recorder.RecordDiscardedEvent(DiscardReason.BeforeSend, DataCategory.Attachment);
        recorder.RecordDiscardedEvent(DiscardReason.EventProcessor, DataCategory.Error);
        recorder.RecordDiscardedEvent(DiscardReason.EventProcessor, DataCategory.Error);
        recorder.RecordDiscardedEvent(DiscardReason.QueueOverflow, DataCategory.Security);
        recorder.RecordDiscardedEvent(DiscardReason.QueueOverflow, DataCategory.Security);
        recorder.RecordDiscardedEvent(DiscardReason.QueueOverflow, DataCategory.Security);

        // Act
        await httpTransport.SendEnvelopeAsync(Envelope.FromEvent(new SentryEvent()));

        // Assert
        recorder.DiscardedEvents.Should().BeEquivalentTo(new Dictionary<DiscardReasonWithCategory, int>
        {
            // These are the original items recorded.  They should still be there.
            {DiscardReason.BeforeSend.WithCategory(DataCategory.Attachment), 1},
            {DiscardReason.EventProcessor.WithCategory(DataCategory.Error), 2},
            {DiscardReason.QueueOverflow.WithCategory(DataCategory.Security), 3},

            // We also expect two new items recorded, due to the forced HTTP failure.
            {DiscardReason.SendError.WithCategory(DataCategory.Error), 1},  // from the event
            {DiscardReason.SendError.WithCategory(DataCategory.Internal), 1} // from the client report
        });
    }

    [Fact]
    public async Task SendEnvelopeAsync_RateLimited_DoesNotRestoreDiscardedEventCounts()
    {
        // Arrange
        using var httpHandler = new RecordingHttpMessageHandler(
            new FakeHttpMessageHandler(
                () => new HttpResponseMessage((HttpStatusCode)429)));

        var options = new SentryOptions
        {
            Dsn = ValidDsn,
            DiagnosticLogger = _testOutputLogger,
            SendClientReports = true,
            Debug = true
        };

        var httpTransport = new HttpTransport(options, new HttpClient(httpHandler));

        // some arbitrary discarded events ahead of time
        var recorder = (ClientReportRecorder)options.ClientReportRecorder;
        recorder.RecordDiscardedEvent(DiscardReason.BeforeSend, DataCategory.Attachment);
        recorder.RecordDiscardedEvent(DiscardReason.EventProcessor, DataCategory.Error);
        recorder.RecordDiscardedEvent(DiscardReason.EventProcessor, DataCategory.Error);
        recorder.RecordDiscardedEvent(DiscardReason.QueueOverflow, DataCategory.Security);
        recorder.RecordDiscardedEvent(DiscardReason.QueueOverflow, DataCategory.Security);
        recorder.RecordDiscardedEvent(DiscardReason.QueueOverflow, DataCategory.Security);

        // Act
        await httpTransport.SendEnvelopeAsync(Envelope.FromEvent(new SentryEvent()));

        // Assert
        var totalCounts = recorder.DiscardedEvents.Values.Sum();
        Assert.Equal(0, totalCounts);
    }

    [Fact]
    public async Task SendEnvelopeAsync_AttachmentFail_DropsItem()
    {
        // Arrange
        using var httpHandler = new RecordingHttpMessageHandler(
            new FakeHttpMessageHandler());

        var logger = new InMemoryDiagnosticLogger();

        var httpTransport = new HttpTransport(
            new SentryOptions
            {
                Dsn = ValidDsn,
                MaxAttachmentSize = 1,
                DiagnosticLogger = logger,
                Debug = true
            },
            new HttpClient(httpHandler));

        var attachment = new SentryAttachment(
            AttachmentType.Default,
            new FileAttachmentContent("test1.txt"),
            "test1.txt",
            null);

        using var envelope = Envelope.FromEvent(
            new SentryEvent(),
            new[] { attachment },
            logger: logger);

        // Act
        await httpTransport.SendEnvelopeAsync(envelope);

        var lastRequest = httpHandler.GetRequests().Last();
        var actualEnvelopeSerialized = await lastRequest.Content!.ReadAsStringAsync();

        // Assert
        // (the envelope should have only one item)

        logger.Entries.Should().Contain(e =>
            e.Message == "Failed to add attachment: {0}." &&
            (string)e.Args[0] == "test1.txt");

        actualEnvelopeSerialized.Should().NotContain("test1.txt");
    }

    [Fact]
    public async Task SendEnvelopeAsync_AttachmentTooLarge_DropsItem()
    {
        // Arrange
        using var httpHandler = new RecordingHttpMessageHandler(
            new FakeHttpMessageHandler());

        var logger = new InMemoryDiagnosticLogger();

        var httpTransport = new HttpTransport(
            new SentryOptions
            {
                Dsn = ValidDsn,
                MaxAttachmentSize = 1,
                DiagnosticLogger = logger,
                Debug = true
            },
            new HttpClient(httpHandler));

        var attachmentNormal = new SentryAttachment(
            AttachmentType.Default,
            new StreamAttachmentContent(new MemoryStream(new byte[] { 1 })),
            "test1.txt",
            null);

        var attachmentTooBig = new SentryAttachment(
            AttachmentType.Default,
            new StreamAttachmentContent(new MemoryStream(new byte[] { 1, 2, 3, 4, 5 })),
            "test2.txt",
            null);

        using var envelope = Envelope.FromEvent(
            new SentryEvent(),
            new[] { attachmentNormal, attachmentTooBig });

        // Act
        await httpTransport.SendEnvelopeAsync(envelope);

        var lastRequest = httpHandler.GetRequests().Last();
        var actualEnvelopeSerialized = await lastRequest.Content!.ReadAsStringAsync();

        // Assert
        // (the envelope should have only one item)

        logger.Entries.Should().Contain(e =>
            string.Format(e.Message, e.Args) == "HttpTransport: Attachment 'test2.txt' dropped because it's too large (5 bytes).");

        actualEnvelopeSerialized.Should().NotContain("test2.txt");
    }

    [Fact]
    public async Task SendEnvelopeAsync_HeapDumpAttachmentTooLarge_FileIsDeleted()
    {
        // Arrange
        using var httpHandler = new RecordingHttpMessageHandler(
            new FakeHttpMessageHandler());

        var tempFilePath = Path.GetTempFileName();
        File.WriteAllBytes(tempFilePath, new byte[] { 1, 2, 3, 4, 5 });

        var httpTransport = new HttpTransport(
            new SentryOptions
            {
                Dsn = ValidDsn,
                MaxAttachmentSize = 1,
                Debug = true
            },
            new HttpClient(httpHandler));

        var heapDumpAttachment = new SentryAttachment(
            AttachmentType.HeapDump,
            new FileAttachmentContent(tempFilePath, readFileAsynchronously: true, deleteOnClose: true),
            Path.GetFileName(tempFilePath),
            null);

        using var envelope = Envelope.FromEvent(
            new SentryEvent(),
            [heapDumpAttachment]);

        try
        {
            // Act
            await httpTransport.SendEnvelopeAsync(envelope);

            // The oversized item is dropped before sending, so it never reaches the processed
            // envelope. The original envelope still owns it, so the file survives until that
            // envelope is disposed - which is what BackgroundWorker does after each send.
            File.Exists(tempFilePath).Should().BeTrue();

            envelope.Dispose();

            // Assert
            File.Exists(tempFilePath).Should().BeFalse();
        }
        finally
        {
            if (File.Exists(tempFilePath))
            {
                File.Delete(tempFilePath);
            }
        }
    }

    [Fact]
    public async Task SendEnvelopeAsync_HeapDumpAttachmentSentSuccessfully_FileIsDeleted()
    {
        // Arrange
        using var httpHandler = new RecordingHttpMessageHandler(
            new FakeHttpMessageHandler());

        var tempFilePath = Path.GetTempFileName();
        File.WriteAllBytes(tempFilePath, new byte[] { 1, 2, 3, 4, 5 });

        var httpTransport = new HttpTransport(
            new SentryOptions
            {
                Dsn = ValidDsn,
                // Large enough that this attachment is NOT dropped for being too big
                MaxAttachmentSize = 1_000_000,
                Debug = true
            },
            new HttpClient(httpHandler));

        var heapDumpAttachment = new SentryAttachment(
            AttachmentType.HeapDump,
            new FileAttachmentContent(tempFilePath, readFileAsynchronously: true, deleteOnClose: true),
            Path.GetFileName(tempFilePath),
            null);

        using var envelope = Envelope.FromEvent(
            new SentryEvent(),
            [heapDumpAttachment]);

        try
        {
            // Act
            await httpTransport.SendEnvelopeAsync(envelope);

            // The transport doesn't own the envelope items, so the file outlives the send.
            File.Exists(tempFilePath).Should().BeTrue();

            envelope.Dispose();

            // Assert
            // The file is streamed as part of the successful send, and is deleted once the
            // stream backing the envelope item is closed - which happens when the owning
            // envelope is disposed, as BackgroundWorker does after each send.
            File.Exists(tempFilePath).Should().BeFalse();
        }
        finally
        {
            if (File.Exists(tempFilePath))
            {
                File.Delete(tempFilePath);
            }
        }
    }

    [Fact]
    public async Task SendEnvelopeAsync_NonHeapDumpAttachment_FileIsNotDeleted()
    {
        // Arrange
        using var httpHandler = new RecordingHttpMessageHandler(
            new FakeHttpMessageHandler());

        var tempFilePath = Path.GetTempFileName();
        File.WriteAllBytes(tempFilePath, new byte[] { 1, 2, 3, 4, 5 });

        var httpTransport = new HttpTransport(
            new SentryOptions
            {
                Dsn = ValidDsn,
                MaxAttachmentSize = 1_000_000,
                Debug = true
            },
            new HttpClient(httpHandler));

        var normalAttachment = new SentryAttachment(
            AttachmentType.Default,
            new FileAttachmentContent(tempFilePath),
            Path.GetFileName(tempFilePath),
            null);

        using var envelope = Envelope.FromEvent(
            new SentryEvent(),
            [normalAttachment]);

        try
        {
            // Act
            await httpTransport.SendEnvelopeAsync(envelope);

            // Assert
            File.Exists(tempFilePath).Should().BeTrue();
        }
        finally
        {
            File.Delete(tempFilePath);
        }
    }

    [Fact]
    public async Task SendEnvelopeAsync_ItemRateLimit_PromotesNextSessionWithSameId()
    {
        // Arrange
        using var httpHandler = new RecordingHttpMessageHandler(
            new FakeHttpMessageHandler(
                () => SentryResponses.GetRateLimitResponse("1:session")
            ));

        var clock = new MockClock(DateTimeOffset.UtcNow);
        var httpTransport = new HttpTransport(
            new SentryOptions
            {
                Dsn = ValidDsn
            },
            new HttpClient(httpHandler),
            backpressureMonitor: null,
            clock: clock);

        var session = new SentrySession("foo", "bar", "baz");

        // First request always goes through
        await httpTransport.SendEnvelopeAsync(Envelope.FromEvent(new SentryEvent()));

        // Send session update with init=true
        await httpTransport.SendEnvelopeAsync(Envelope.FromEvent(new SentryEvent(), null, session.CreateUpdate(true, DateTimeOffset.Now)));

        clock.SetUtcNow(clock.GetUtcNow() + TimeSpan.FromDays(1));

        // Act

        // Send another update with init=false (should get promoted)
        await httpTransport.SendEnvelopeAsync(Envelope.FromEvent(new SentryEvent(), null, session.CreateUpdate(false, DateTimeOffset.Now)));

        var lastRequest = httpHandler.GetRequests().Last();
        var actualEnvelopeSerialized = await lastRequest.Content!.ReadAsStringAsync();

        // Assert
        actualEnvelopeSerialized.Should().Contain("\"init\":true");
    }

    [Fact]
    public async Task SendEnvelopeAsync_ItemRateLimit_DoesNotAffectNextSessionWithDifferentId()
    {
        // Arrange
        using var httpHandler = new RecordingHttpMessageHandler(
            new FakeHttpMessageHandler(
                () => SentryResponses.GetRateLimitResponse("1:session")
            ));

        var clock = new MockClock(DateTimeOffset.UtcNow);
        var httpTransport = new HttpTransport(
            new SentryOptions
            {
                Dsn = ValidDsn
            },
            new HttpClient(httpHandler),
            backpressureMonitor: null,
            clock: clock);

        var session = new SentrySession("foo", "bar", "baz");

        // First request always goes through
        await httpTransport.SendEnvelopeAsync(Envelope.FromEvent(new SentryEvent()));

        // Send session update with init=true
        await httpTransport.SendEnvelopeAsync(Envelope.FromEvent(new SentryEvent(), null, session.CreateUpdate(true, DateTimeOffset.Now)));

        clock.SetUtcNow(clock.GetUtcNow() + TimeSpan.FromDays(1));

        // Act

        // Send an update for different session with init=false (should NOT get promoted)
        var nextSession = new SentrySession("foo2", "bar2", "baz2");
        await httpTransport.SendEnvelopeAsync(Envelope.FromEvent(new SentryEvent(), null, nextSession.CreateUpdate(false, DateTimeOffset.Now)));

        var lastRequest = httpHandler.GetRequests().Last();
        var actualEnvelopeSerialized = await lastRequest.Content!.ReadAsStringAsync();

        // Assert
        actualEnvelopeSerialized.Should().NotContain("\"init\":true");
    }

    [Fact]
    public void CreateRequest_AuthHeader_IsSet()
    {
        // Arrange
        var httpTransport = new HttpTransport(
            new SentryOptions { Dsn = ValidDsn },
            new HttpClient());

        var envelope = Envelope.FromEvent(new SentryEvent());

        // Act
        using var request = httpTransport.CreateRequest(envelope);
        var authHeader = request.Headers.GetValues("X-Sentry-Auth").FirstOrDefault();

        // Assert
        authHeader.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void CreateRequest_AuthHeader_IncludesVersion()
    {
        // Arrange
        var httpTransport = new HttpTransport(
            new SentryOptions { Dsn = ValidDsn },
            new HttpClient());

        var envelope = Envelope.FromEvent(new SentryEvent());

        // Act
        using var request = httpTransport.CreateRequest(envelope);
        var authHeader = request.Headers.GetValues("X-Sentry-Auth").First();

        // Assert
        var versionString = Regex.Match(authHeader, @"sentry_client=(\S+),sentry_key").Groups[1].Value;
        Assert.Contains(versionString, $"{SdkVersion.Instance.Name}/{SdkVersion.Instance.Version}");
    }

    [Fact]
    public void CreateRequest_RequestMethod_Post()
    {
        // Arrange
        var httpTransport = new HttpTransport(
            new SentryOptions { Dsn = ValidDsn },
            new HttpClient());

        var envelope = Envelope.FromEvent(new SentryEvent());

        // Act
        var request = httpTransport.CreateRequest(envelope);

        // Assert
        request.Method.Should().Be(HttpMethod.Post);
    }

    [Fact]
    public void CreateRequest_SentryUrl_FromOptions()
    {
        // Arrange
        var httpTransport = new HttpTransport(
            new SentryOptions { Dsn = ValidDsn },
            new HttpClient());

        var envelope = Envelope.FromEvent(new SentryEvent());

        var uri = Dsn.Parse(ValidDsn).GetEnvelopeEndpointUri();

        // Act
        var request = httpTransport.CreateRequest(envelope);

        // Assert
        request.RequestUri.Should().Be(uri);
    }

    [Fact]
    public async Task CreateRequest_Content_IncludesEvent()
    {
        // Arrange
        var httpTransport = new HttpTransport(
            new SentryOptions { Dsn = ValidDsn },
            new HttpClient());

        var envelope = Envelope.FromEvent(new SentryEvent());

        // Act
        var request = httpTransport.CreateRequest(envelope);
        var requestContent = await request.Content!.ReadAsStringAsync();

        // Assert
        requestContent.Should().Contain(envelope.TryGetEventId().ToString());
    }

    [Fact]
    public void ProcessEnvelope_EmptyEnvelope_DoesNotLogRateLimiting()
    {
        var logger = new InMemoryDiagnosticLogger();
        var options = new SentryOptions
        {
            Dsn = ValidDsn,
            Debug = true,
            DiagnosticLogger = logger
        };

        var httpTransport = Substitute.For<HttpTransportBase>(options, null, null);
        var envelope = new Envelope(
            new Dictionary<string, object> { ["event_id"] = "11111111111111111111111111111111" },
            []);

        var processedEnvelope = httpTransport.ProcessEnvelope(envelope);

        processedEnvelope.Items.Should().BeEmpty();
        logger.Entries.Should().NotContain(e =>
            e.Message.Contains("rate-limit", StringComparison.OrdinalIgnoreCase) ||
            e.Message.Contains("rate limited", StringComparison.OrdinalIgnoreCase) ||
            (e.Args != null && e.Args.Any(a =>
                a != null &&
                (a.ToString()!.Contains("rate-limit", StringComparison.OrdinalIgnoreCase) ||
                 a.ToString()!.Contains("rate limited", StringComparison.OrdinalIgnoreCase)))));
        logger.Entries.Should().Contain(e => e.Message.Contains("contained no items"));
    }

    [Fact]
    public void ProcessEnvelope_SendClientReportsDisabled_ShouldNotAttachClientReport()
    {
        var options = new SentryOptions
        {
            // Disable sending of client reports
            SendClientReports = false
        };

        var httpTransport = Substitute.For<HttpTransportBase>(options, null, null);

        var recorder = options.ClientReportRecorder;
        recorder.RecordDiscardedEvent(DiscardReason.QueueOverflow, DataCategory.Error);

        var envelope = Envelope.FromEvent(new SentryEvent());
        var processedEnvelope = httpTransport.ProcessEnvelope(envelope);

        // There should only be the one event in the envelope
        Assert.Single(processedEnvelope.Items);
        Assert.Equal("event", processedEnvelope.Items[0].TryGetType());
    }

    [Fact]
    public void ProcessEnvelope_SendClientReportsEnabled_ShouldReportTransactionsAndSpans()
    {
        // Arrange
        var options = new SentryOptions
        {
            SendClientReports = true,
            ClientReportRecorder = Substitute.For<IClientReportRecorder>()
        };

        var httpTransport = Substitute.For<HttpTransportBase>(options, null, null);
        var transactionCategory = new RateLimitCategory(EnvelopeItem.TypeValueTransaction);
        httpTransport.CategoryLimitResets.Extend(transactionCategory, DateTimeOffset.UtcNow.AddMonths(1));

        var hub = Substitute.For<IHub>();
        var tracer = new TransactionTracer(hub, "name", "op");
        var span1 = (SpanTracer)tracer.StartChild(null, tracer.SpanId, "span1");
        tracer.StartChild(null, span1.SpanId, "span2");
        tracer.StartChild(null, tracer.SpanId, "span3");
        var transaction = new SentryTransaction(tracer);
        var envelope = Envelope.FromTransaction(transaction);

        // Act
        var processedEnvelope = httpTransport.ProcessEnvelope(envelope);

        // Assert
        processedEnvelope.Items.Should().BeEmpty();
        options.ClientReportRecorder.Received(1).RecordDiscardedEvent(DiscardReason.RateLimitBackoff, DataCategory.Transaction, 1);
        // 1 for each span + 1 for the transaction root span
        var expectedDiscardedSpanCount = transaction.Spans.Count + 1;
        options.ClientReportRecorder.Received(1).RecordDiscardedEvent(DiscardReason.RateLimitBackoff, DataCategory.Span, expectedDiscardedSpanCount);
    }

    [Theory]
    [InlineData("60:error", "10:error")]
    [InlineData("10:error", "60:error")]
    public async Task SendEnvelopeAsync_RateLimitsInSuccessiveResponses_KeepsLongerRateLimit(string firstRateLimit, string secondRateLimit)
    {
        // Arrange
        var clock = new MockClock(DateTimeOffset.UtcNow);
        var requestCount = 0;
        using var httpHandler = new FakeHttpMessageHandler(() =>
        {
            requestCount++;
            return SentryResponses.GetRateLimitResponse(requestCount == 1 ? firstRateLimit : secondRateLimit);
        });

        var httpTransport = new HttpTransport(
            new SentryOptions
            {
                Dsn = ValidDsn,
                DiagnosticLogger = _testOutputLogger,
                SendClientReports = false,
                Debug = true
            },
            new HttpClient(httpHandler),
            null,
            clock: clock);

        await httpTransport.SendEnvelopeAsync(Envelope.FromEvent(new SentryEvent()));
        var transaction = new SentryTransaction("test", "test.op") { IsSampled = true };
        await httpTransport.SendEnvelopeAsync(Envelope.FromTransaction(transaction));
        clock.SetUtcNow(clock.GetUtcNow().AddSeconds(30));

        // Act
        await httpTransport.SendEnvelopeAsync(Envelope.FromEvent(new SentryEvent()));

        // Assert
        requestCount.Should().Be(2);
    }

    [Fact]
    public async Task SendEnvelopeAsync_RateLimited_CallsBackpressureMonitor()
    {
        // Arrange
        using var httpHandler = new RecordingHttpMessageHandler(
            new FakeHttpMessageHandler(
                () => SentryResponses.GetRateLimitResponse("1234:error, 897:transaction")
            ));

        using var backpressureMonitor = new BackpressureMonitor(null, _fakeClock, false);
        var options = new SentryOptions
        {
            Dsn = ValidDsn,
            DiagnosticLogger = _testOutputLogger,
            SendClientReports = false,
            ClientReportRecorder = Substitute.For<IClientReportRecorder>(),
            Debug = true
        };

        var httpTransport = new HttpTransport(
            options,
            new HttpClient(httpHandler),
            backpressureMonitor,
            clock: _fakeClock
        );

        // Act
        await httpTransport.SendEnvelopeAsync(Envelope.FromEvent(new SentryEvent()));

        // Assert
        backpressureMonitor.LastRateLimitEventTicks.Should().Be(_fakeClock.GetUtcNow().Ticks);
        backpressureMonitor.IsHealthy.Should().BeFalse();
    }

    [Fact]
    public async Task SendEnvelopeAsync_Response413WithJsonMessage_LogsSizeLimitError()
    {
        // Arrange
        const string expectedDetail = "Envelope too large";
        var expectedCauses = new[] { "max size exceeded" };

        var httpHandler = Substitute.For<MockableHttpMessageHandler>();

        httpHandler.VerifiableSendAsync(Arg.Any<HttpRequestMessage>(), Arg.Any<CancellationToken>())
            .Returns(_ => SentryResponses.GetJsonErrorResponse(HttpStatusCode.RequestEntityTooLarge, expectedDetail, expectedCauses));

        var logger = new InMemoryDiagnosticLogger();

        var httpTransport = new HttpTransport(
            new SentryOptions
            {
                Dsn = ValidDsn,
                Debug = true,
                DiagnosticLogger = logger
            },
            new HttpClient(httpHandler));

        var envelope = Envelope.FromEvent(new SentryEvent());

        // Act
        await httpTransport.SendEnvelopeAsync(envelope);

        // Assert
        var errorEntry = logger.Entries.FirstOrDefault(e =>
            e.Level == SentryLevel.Error &&
            e.Message.Contains("exceeded the maximum allowed size"));

        errorEntry.Should().NotBeNull();
        errorEntry!.Message.Should().Contain("Consider reducing attachment sizes");
        errorEntry.Args[2].ToString().Should().Contain(expectedDetail);
        errorEntry.Args[2].ToString().Should().Contain(expectedCauses[0]);
    }

    [Fact]
    public async Task SendEnvelopeAsync_Response413WithTextMessage_LogsSizeLimitError()
    {
        // Arrange
        const string expectedMessage = "413 Request Entity Too Large";

        var httpHandler = Substitute.For<MockableHttpMessageHandler>();

        httpHandler.VerifiableSendAsync(Arg.Any<HttpRequestMessage>(), Arg.Any<CancellationToken>())
            .Returns(_ => SentryResponses.GetTextErrorResponse(HttpStatusCode.RequestEntityTooLarge, expectedMessage));

        var logger = new InMemoryDiagnosticLogger();

        var httpTransport = new HttpTransport(
            new SentryOptions
            {
                Dsn = ValidDsn,
                Debug = true,
                DiagnosticLogger = logger
            },
            new HttpClient(httpHandler));

        var envelope = Envelope.FromEvent(new SentryEvent());

        // Act
        await httpTransport.SendEnvelopeAsync(envelope);

        // Assert
        var errorEntry = logger.Entries.FirstOrDefault(e =>
            e.Level == SentryLevel.Error &&
            e.Message.Contains("exceeded the maximum allowed size"));

        errorEntry.Should().NotBeNull();
        errorEntry!.Message.Should().Contain("Consider reducing attachment sizes");
        errorEntry.Args[2].ToString().Should().Contain(expectedMessage);
    }

    [Fact]
    public async Task SendEnvelopeAsync_Response413_RecordsSendErrorDiscard()
    {
        // Arrange
        using var httpHandler = new RecordingHttpMessageHandler(
            new FakeHttpMessageHandler(
                () => SentryResponses.GetJsonErrorResponse(HttpStatusCode.RequestEntityTooLarge, "Too large")));

        var options = new SentryOptions
        {
            Dsn = ValidDsn,
            DiagnosticLogger = _testOutputLogger,
            SendClientReports = true,
            Debug = true
        };

        var httpTransport = new HttpTransport(options, new HttpClient(httpHandler));

        var recorder = (ClientReportRecorder)options.ClientReportRecorder;

        // Act
        await httpTransport.SendEnvelopeAsync(Envelope.FromEvent(new SentryEvent()));

        // Assert - should use SendError, not NetworkError
        recorder.DiscardedEvents.Should().ContainKey(DiscardReason.SendError.WithCategory(DataCategory.Error));
        recorder.DiscardedEvents.Should().NotContainKey(DiscardReason.NetworkError.WithCategory(DataCategory.Error));
    }

    [Fact]
    public async Task SendEnvelopeAsync_Response429WithJsonMessage_LogsWarning()
    {
        // Arrange
        const string expectedDetail = "Sentry dropped data due to a quota or internal rate limit being reached.";

        var httpHandler = Substitute.For<MockableHttpMessageHandler>();

        httpHandler.VerifiableSendAsync(Arg.Any<HttpRequestMessage>(), Arg.Any<CancellationToken>())
            .Returns(_ => SentryResponses.GetJsonErrorResponse((HttpStatusCode)429, expectedDetail));

        var logger = new InMemoryDiagnosticLogger();

        var httpTransport = new HttpTransport(
            new SentryOptions
            {
                Dsn = ValidDsn,
                Debug = true,
                DiagnosticLogger = logger
            },
            new HttpClient(httpHandler));

        var envelope = Envelope.FromEvent(new SentryEvent());

        // Act
        await httpTransport.SendEnvelopeAsync(envelope);

        // Assert
        var warningEntry = logger.Entries.FirstOrDefault(e =>
            e.Level == SentryLevel.Warning &&
            e.Message.Contains("due to rate limiting"));

        warningEntry.Should().NotBeNull();
        warningEntry!.Message.Should().Contain("exceeded your quota");
        warningEntry.Args[2].ToString().Should().Contain(expectedDetail);

        // Should NOT have an error-level log for this
        logger.Entries.Should().NotContain(e =>
            e.Level == SentryLevel.Error &&
            e.Message.Contains("Sentry rejected the envelope"));
    }

    [Fact]
    public async Task SendEnvelopeAsync_Response429WithTextMessage_LogsWarning()
    {
        // Arrange
        const string expectedMessage = "Rate limited";

        var httpHandler = Substitute.For<MockableHttpMessageHandler>();

        httpHandler.VerifiableSendAsync(Arg.Any<HttpRequestMessage>(), Arg.Any<CancellationToken>())
            .Returns(_ => SentryResponses.GetTextErrorResponse((HttpStatusCode)429, expectedMessage));

        var logger = new InMemoryDiagnosticLogger();

        var httpTransport = new HttpTransport(
            new SentryOptions
            {
                Dsn = ValidDsn,
                Debug = true,
                DiagnosticLogger = logger
            },
            new HttpClient(httpHandler));

        var envelope = Envelope.FromEvent(new SentryEvent());

        // Act
        await httpTransport.SendEnvelopeAsync(envelope);

        // Assert
        var warningEntry = logger.Entries.FirstOrDefault(e =>
            e.Level == SentryLevel.Warning &&
            e.Message.Contains("due to rate limiting"));

        warningEntry.Should().NotBeNull();
        warningEntry!.Args[2].ToString().Should().Contain(expectedMessage);

        // Should NOT have an error-level log for this
        logger.Entries.Should().NotContain(e =>
            e.Level == SentryLevel.Error &&
            e.Message.Contains("Sentry rejected the envelope"));
    }

    [Fact]
    public async Task SendEnvelopeAsync_TransactionRateLimited_ErrorEnvelopeStillSent()
    {
        // Arrange
        // Note this goes through DefaultSentryHttpClientFactory, so that the RetryAfterHandler is part of the
        // pipeline, as it is in production. See https://github.com/getsentry/sentry-dotnet/issues/3947
        var requestCount = 0;
        using var httpHandler = new FakeHttpMessageHandler(() =>
        {
            requestCount++;
            return requestCount == 1
                ? SentryResponses.GetRateLimitResponse(
                    "60:transaction;profile;span:organization:transaction_usage_exceeded, " +
                    "60:transaction:project:project_quota_transaction_usage_exceeded")
                : SentryResponses.GetOkResponse();
        });

        var options = new SentryOptions
        {
            Dsn = ValidDsn,
            DiagnosticLogger = _testOutputLogger,
            Debug = true,
            CreateHttpMessageHandler = () => httpHandler
        };

        var httpTransport = new HttpTransport(
            options,
            new DefaultSentryHttpClientFactory().Create(options),
            null,
            clock: _fakeClock);

        // Act
        // Transactions are over quota...
        var transaction = new SentryTransaction("test", "test.op") { IsSampled = true };
        await httpTransport.SendEnvelopeAsync(Envelope.FromTransaction(transaction));

        // ...but errors are not, so this one should still go out
        await httpTransport.SendEnvelopeAsync(Envelope.FromEvent(new SentryEvent()));

        // Assert
        requestCount.Should().Be(2);
    }
    [Theory]
    [InlineData("log_byte", EnvelopeItem.TypeValueLog)]
    [InlineData("trace_metric_byte", EnvelopeItem.TypeValueTraceMetric)]
    public async Task SendEnvelopeAsync_ByteRateLimited_StopsRequestsUntilLimitExpires(string category, string itemType)
    {
        // Arrange
        var clock = new MockClock(DateTimeOffset.UtcNow);
        using var httpHandler = new RecordingHttpMessageHandler(
            new FakeHttpMessageHandler(
                () => SentryResponses.GetRateLimitResponse($"60:{category}:organization:usage_exceeded")));

        var options = new SentryOptions
        {
            Dsn = ValidDsn,
            DiagnosticLogger = _testOutputLogger,
            Debug = true,
            CreateHttpMessageHandler = () => httpHandler
        };

        var httpTransport = new HttpTransport(
            options,
            new DefaultSentryHttpClientFactory().Create(options),
            null,
            clock: clock);

        // Act & Assert
        await httpTransport.SendEnvelopeAsync(CreateEnvelope(itemType));
        httpHandler.GetRequests().Should().HaveCount(1);

        await httpTransport.SendEnvelopeAsync(CreateEnvelope(itemType));
        await httpTransport.SendEnvelopeAsync(CreateEnvelope(itemType));
        httpHandler.GetRequests().Should().HaveCount(1);

        clock.SetUtcNow(clock.GetUtcNow().AddSeconds(61));
        await httpTransport.SendEnvelopeAsync(CreateEnvelope(itemType));
        httpHandler.GetRequests().Should().HaveCount(2);
    }

    [Fact]
    public async Task SendEnvelopeAsync_AllItemsRateLimited_AttachesClientReportToNextEnvelope()
    {
        // Arrange
        using var httpHandler = new RecordingHttpMessageHandler(
            new FakeHttpMessageHandler(
                () => SentryResponses.GetRateLimitResponse("60:log_byte")));

        var options = new SentryOptions
        {
            Dsn = ValidDsn,
            DiagnosticLogger = _testOutputLogger,
            Debug = true
        };

        var httpTransport = new HttpTransport(options, new HttpClient(httpHandler), null, clock: _fakeClock);

        await httpTransport.SendEnvelopeAsync(CreateEnvelope(EnvelopeItem.TypeValueLog));

        // Act
        await httpTransport.SendEnvelopeAsync(CreateEnvelope(EnvelopeItem.TypeValueLog));
        await httpTransport.SendEnvelopeAsync(CreateEnvelope(EnvelopeItem.TypeValueLog));
        await httpTransport.SendEnvelopeAsync(Envelope.FromEvent(new SentryEvent()));

        // Assert
        var requests = httpHandler.GetRequests();
        requests.Should().HaveCount(2);
        var body = await requests.Last().Content!.ReadAsStringAsync();
        body.Should().Contain("""{"reason":"ratelimit_backoff","category":"log_item","quantity":2}""");
    }

    [Fact]
    public async Task SendEnvelopeAsync_OnlyClientReportLeftAfterRateLimit_RestoresCountsWithoutSending()
    {
        // Arrange
        using var httpHandler = new RecordingHttpMessageHandler(
            new FakeHttpMessageHandler(
                () => SentryResponses.GetRateLimitResponse("60:log_byte")));

        var options = new SentryOptions
        {
            Dsn = ValidDsn,
            DiagnosticLogger = _testOutputLogger,
            Debug = true
        };

        var httpTransport = new HttpTransport(options, new HttpClient(httpHandler), null, clock: _fakeClock);

        await httpTransport.SendEnvelopeAsync(CreateEnvelope(EnvelopeItem.TypeValueLog));

        var clientReport = new ClientReport(_fakeClock.GetUtcNow(),
            new Dictionary<DiscardReasonWithCategory, int>
            {
                { DiscardReason.BeforeSend.WithCategory(DataCategory.Error), 3 }
            });

        // The CachingTransport attaches client reports before the envelope gets here
        using var envelope = CreateEnvelope(EnvelopeItem.TypeValueLog)
            .WithItem(EnvelopeItem.FromClientReport(clientReport));
        using var stream = new MemoryStream();
        await envelope.SerializeAsync(stream, _testOutputLogger);
        stream.Position = 0;
        using var cachedEnvelope = await Envelope.DeserializeAsync(stream);

        // Act
        await httpTransport.SendEnvelopeAsync(cachedEnvelope);

        // Assert
        httpHandler.GetRequests().Should().HaveCount(1);
        var recorder = (ClientReportRecorder)options.ClientReportRecorder;
        recorder.DiscardedEvents.Should().Contain(DiscardReason.BeforeSend.WithCategory(DataCategory.Error), 3);
        recorder.DiscardedEvents.Should().Contain(DiscardReason.RateLimitBackoff.WithCategory(DataCategory.LogItem), 1);
    }

    [Fact]
    public async Task SendEnvelopeAsync_StandaloneClientReport_IsSent()
    {
        // Arrange
        using var httpHandler = new RecordingHttpMessageHandler(new FakeHttpMessageHandler());

        var options = new SentryOptions
        {
            Dsn = ValidDsn,
            DiagnosticLogger = _testOutputLogger,
            Debug = true
        };

        var httpTransport = new HttpTransport(options, new HttpClient(httpHandler), null, clock: _fakeClock);

        var clientReport = new ClientReport(_fakeClock.GetUtcNow(),
            new Dictionary<DiscardReasonWithCategory, int>
            {
                { DiscardReason.BeforeSend.WithCategory(DataCategory.Error), 3 }
            });
        using var envelope = Envelope.FromClientReport(clientReport);

        // Act
        await httpTransport.SendEnvelopeAsync(envelope);

        // Assert
        httpHandler.GetRequests().Should().HaveCount(1);
    }

    private static Envelope CreateEnvelope(string itemType) =>
        new(new Dictionary<string, object>(),
        [
            new EnvelopeItem(new Dictionary<string, object> { ["type"] = itemType }, new EmptySerializable())
        ]);
}
