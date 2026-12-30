using Sentry.Internal.Http;

namespace Sentry.Tests.Internals.Http;

public class CachingTransportTests : IDisposable
{
    private readonly TestOutputDiagnosticLogger _logger;
    private readonly TempDirectory _cacheDirectory;
    private readonly SentryOptions _options;

    public CachingTransportTests(ITestOutputHelper testOutputHelper)
    {
        _logger = Substitute.ForPartsOf<TestOutputDiagnosticLogger>(testOutputHelper);
        _cacheDirectory = new TempDirectory();
        _options = new SentryOptions
        {
            Dsn = ValidDsn,
            DiagnosticLogger = _logger,
            Debug = true,
            CacheDirectoryPath = _cacheDirectory.Path,
            NetworkStatusListener = FakeReliableNetworkStatusListener.Instance
        };
    }

    public void Dispose()
    {
        _cacheDirectory.Dispose();
    }

    [Fact]
    public async Task WithAttachment()
    {
        // Arrange
        string httpContent = null;
        Exception exception = null;
        var innerTransport = new HttpTransport(_options, new HttpClient(new CallbackHttpClientHandler(async message =>
         {
             try
             {
                 httpContent = await message.Content!.ReadAsStringAsync();
             }
             catch (Exception readStreamException)
             {
                 exception = readStreamException;
             }
         })));

        await using var transport = CachingTransport.Create(innerTransport, _options, startWorker: false);

        const string attachmentContent = "test-attachment";
        var tempFile = Path.GetTempFileName();

#if NETCOREAPP
        await File.WriteAllTextAsync(tempFile, attachmentContent);
#else
        File.WriteAllText(tempFile, attachmentContent);
#endif

        try
        {
            var attachment = new SentryAttachment(AttachmentType.Default, new FileAttachmentContent(tempFile), "Attachment.txt", null);
            using var envelope = Envelope.FromEvent(new SentryEvent(), attachments: new[] { attachment });

            // Act
            await transport.SendEnvelopeAsync(envelope);
            await transport.FlushAsync();

            // Assert
            Assert.Contains(attachmentContent, httpContent);
            if (exception != null)
            {
                throw exception;
            }
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task WithHeapDumpAttachment_DeletesLocalFileButStillSendsIt()
    {
        // Arrange
        string httpContent = null;
        var innerTransport = new HttpTransport(_options, new HttpClient(new CallbackHttpClientHandler(async message =>
        {
            httpContent = await message.Content!.ReadAsStringAsync();
        })));

        await using var transport = CachingTransport.Create(innerTransport, _options, startWorker: false);

        const string dumpContent = "fake heap dump";
        var dumpFile = Path.Combine(_cacheDirectory.Path, "dump.gcdump");
        File.WriteAllText(dumpFile, dumpContent);

        var attachment = new SentryAttachment(
            AttachmentType.HeapDump,
            new FileAttachmentContent(dumpFile, readFileAsynchronously: true, deleteOnClose: true),
            "dump.gcdump",
            null);

        var envelope = Envelope.FromEvent(new SentryEvent(), attachments: new[] { attachment });

        // Act
        // The caching transport writes the envelope (including the dump) to the cache directory
        // before the envelope is disposed, which is what BackgroundWorker does after each send.
        await transport.SendEnvelopeAsync(envelope);
        File.Exists(dumpFile).Should().BeTrue("the dump must survive until it has been cached");

        envelope.Dispose();
        await transport.FlushAsync();

        // Assert
        File.Exists(dumpFile).Should().BeFalse("the dump should be deleted once the envelope is disposed");
        httpContent.Should().Contain(dumpContent, "the cached copy should still be sent to Sentry");
    }

    [Fact]
    public async Task WorksInBackground()
    {
        // Arrange
        using var innerTransport = new FakeTransport();
        await using var transport = CachingTransport.Create(innerTransport, _options);

        // Attach to the EnvelopeSent event. We'll wait for that below.
        // ReSharper disable once AccessToDisposedClosure
        using var waiter = new Waiter<Envelope>(handler => innerTransport.EnvelopeSent += handler);

        // Act
        using var envelope = Envelope.FromEvent(new SentryEvent());
        await transport.SendEnvelopeAsync(envelope);

        // wait for the inner transport to signal that it sent the envelope
        await waiter.WaitAsync(TimeSpan.FromSeconds(7));

        // Assert
        var sentEnvelope = innerTransport.GetSentEnvelopes().Single();
        sentEnvelope.Should().BeEquivalentTo(envelope);
    }

    [Fact]
    public async Task ShouldNotLogOperationCanceledExceptionWhenIsCancellationRequested()
    {
        // Arrange
        var capturingCompletionSource = new TaskCompletionSource<object>();
        var cancelingCompletionSource = new TaskCompletionSource<object>();

        var innerTransport = Substitute.For<ITransport>();

        innerTransport
            .SendEnvelopeAsync(Arg.Any<Envelope>(), Arg.Any<CancellationToken>())
            .ReturnsForAnyArgs(async _ =>
            {
                capturingCompletionSource.SetResult(null);
                await Task.WhenAny(cancelingCompletionSource.Task, Task.Delay(TimeSpan.FromSeconds(4)));
                throw new OperationCanceledException();
            });

        await using var transport = CachingTransport.Create(innerTransport, _options);
        using var envelope = Envelope.FromEvent(new SentryEvent());
        await transport.SendEnvelopeAsync(envelope);

        await Task.WhenAny(capturingCompletionSource.Task, Task.Delay(TimeSpan.FromSeconds(3)));
        Assert.True(capturingCompletionSource.Task.IsCompleted, "Inner transport was never called");

        var stopTask = transport.StopWorkerAsync();
        cancelingCompletionSource.SetResult(null); // Unblock the worker
        await stopTask;

        // Assert
        Assert.False(_logger.HasErrorOrFatal, "Error or fatal message logged");
    }

    [Fact]
    public async Task ShouldLogOperationCanceledExceptionWhenNotIsCancellationRequested()
    {
        // Arrange
        var loggerCompletionSource = new TaskCompletionSource<object>();

        _logger
            .When(l =>
                l.Log(SentryLevel.Error,
                    "Exception in CachingTransport worker.",
                    Arg.Any<OperationCanceledException>(),
                    Arg.Any<object[]>()))
            .Do(_ => loggerCompletionSource.SetResult(null));

        var innerTransport = Substitute.For<ITransport>();

        var capturingCompletionSource = new TaskCompletionSource<object>();
        innerTransport
            .SendEnvelopeAsync(Arg.Any<Envelope>(), Arg.Any<CancellationToken>())
            .ThrowsForAnyArgs(_ =>
            {
                capturingCompletionSource.SetResult(null);
                return new OperationCanceledException();
            });

        await using var transport = CachingTransport.Create(innerTransport, _options);
        using var envelope = Envelope.FromEvent(new SentryEvent());
        await transport.SendEnvelopeAsync(envelope);

        // Assert
        await Task.WhenAny(capturingCompletionSource.Task, Task.Delay(TimeSpan.FromSeconds(3)));
        Assert.True(capturingCompletionSource.Task.IsCompleted, "Envelope never reached the transport");
        await Task.WhenAny(loggerCompletionSource.Task, Task.Delay(TimeSpan.FromSeconds(3)));
        Assert.True(loggerCompletionSource.Task.IsCompleted, "Expected log call never received");
    }

    [Fact]
    public async Task EnvelopeReachesInnerTransport()
    {
        // Arrange
        using var innerTransport = new FakeTransport();
        await using var transport = CachingTransport.Create(innerTransport, _options, startWorker: false);

        // Act
        using var envelope = Envelope.FromEvent(new SentryEvent());
        await transport.SendEnvelopeAsync(envelope);
        await transport.FlushAsync();

        // Assert
        var sentEnvelope = innerTransport.GetSentEnvelopes().Single();
        sentEnvelope.Should().BeEquivalentTo(envelope);
    }

    [Fact]
    public async Task MaintainsLimit()
    {
        // Arrange
        _options.MaxCacheItems = 2;
        var innerTransport = Substitute.For<ITransport>();
        await using var transport = CachingTransport.Create(innerTransport, _options, startWorker: false);

        // Act
        for (var i = 0; i < _options.MaxCacheItems + 2; i++)
        {
            using var envelope = Envelope.FromEvent(new SentryEvent());
            await transport.SendEnvelopeAsync(envelope);
        }

        // Assert
        transport.GetCacheLength().Should().BeLessOrEqualTo(_options.MaxCacheItems);
    }

    [Fact]
    public async Task AwareOfExistingFiles()
    {
        // Arrange
        // Send some envelopes with a failing transport to make sure they all stay in cache
        var initialInnerTransport = new FakeFailingTransport();
        await using var initialTransport = CachingTransport.Create(initialInnerTransport, _options, startWorker: false);

        for (var i = 0; i < 3; i++)
        {
            using var envelope = Envelope.FromEvent(new SentryEvent());
            await initialTransport.SendEnvelopeAsync(envelope);
        }

        // Move them all to processing and leave them there (due to FakeFailingTransport)
        await initialTransport.FlushAsync();

        // Act

        // Creating the transport should move files from processing during initialization.
        using var innerTransport = new FakeTransport();
        await using var transport = CachingTransport.Create(innerTransport, _options, startWorker: false);

        // Flushing the worker will ensure all files are processed.
        await transport.FlushAsync();

        // Assert
        innerTransport.GetSentEnvelopes().Should().HaveCount(3);
    }

    [Fact]
    public async Task Handle_Malformed_Envelopes_Gracefully()
    {
        // Arrange
        var cacheDirectoryPath =
            _options.TryGetProcessSpecificCacheDirectoryPath() ??
            throw new InvalidOperationException("Cache directory or DSN is not set.");
        var processingDirectoryPath = Path.Combine(cacheDirectoryPath, "__processing");
        var fileName = $"{Guid.NewGuid()}.envelope";
        var filePath = Path.Combine(processingDirectoryPath, fileName);

        _options.FileSystem.CreateDirectory(processingDirectoryPath);   // Create the processing directory
        _options.FileSystem.CreateFileForWriting(filePath, out var file);
        file.Dispose(); // Make a malformed envelope... just an empty file
        _options.FileSystem.FileExists(filePath).Should().BeTrue();

        // Act
        using var innerTransport = new FakeTransport();
        await using var transport = CachingTransport.Create(innerTransport, _options, startWorker: false);
        await transport.FlushAsync(); // Flush the worker to process

        // Assert
        _options.FileSystem.FileExists(filePath).Should().BeFalse();
    }

    [Fact]
    public async Task Handle_HeaderOnly_Envelopes_Gracefully()
    {
        // Arrange
        var cacheDirectoryPath =
            _options.TryGetProcessSpecificCacheDirectoryPath() ??
            throw new InvalidOperationException("Cache directory or DSN is not set.");
        var fileName = $"{Guid.NewGuid()}.envelope";
        var filePath = Path.Combine(cacheDirectoryPath, fileName);

        _options.FileSystem.CreateDirectory(cacheDirectoryPath);
        _options.FileSystem.CreateFileForWriting(filePath, out var file);
        var header = Encoding.UTF8.GetBytes("{\"event_id\":\"11111111111111111111111111111111\"}\n");
        file.Write(header, 0, header.Length);
        file.Dispose();
        _options.FileSystem.FileExists(filePath).Should().BeTrue();

        var requestCount = 0;
        var innerTransport = new HttpTransport(_options, new HttpClient(new CallbackHttpClientHandler(_ =>
        {
            requestCount++;
            return Task.CompletedTask;
        })));

        // Act
        await using var transport = CachingTransport.Create(innerTransport, _options, startWorker: false);
        await transport.FlushAsync();

        // Assert
        _options.FileSystem.FileExists(filePath).Should().BeFalse();
        requestCount.Should().Be(0);
        _logger.Entries.Should().NotContain(x =>
            x.Message.Contains("rate-limit", StringComparison.OrdinalIgnoreCase) ||
            x.Message.Contains("rate limited", StringComparison.OrdinalIgnoreCase));
        _logger.Entries.Should().Contain(x => x.Message.Contains("contained no items"));
    }

    [Fact]
    public async Task Initialize_LeftoverTempEnvelopeFiles_AreDeleted()
    {
        // Arrange
        var cacheDirectoryPath =
            _options.TryGetProcessSpecificCacheDirectoryPath() ??
            throw new InvalidOperationException("Cache directory or DSN is not set.");
        _options.FileSystem.CreateDirectory(cacheDirectoryPath);

        var tempFilePath = Path.Combine(cacheDirectoryPath, $"{Guid.NewGuid()}.envelope.tmp");
        var envelopeFilePath = Path.Combine(cacheDirectoryPath, $"{Guid.NewGuid()}.envelope");

        _options.FileSystem.CreateFileForWriting(tempFilePath, out var tempFile);
        tempFile.Dispose();
        _options.FileSystem.CreateFileForWriting(envelopeFilePath, out var envelopeFile);
        envelopeFile.Dispose();

        _options.FileSystem.FileExists(tempFilePath).Should().BeTrue();
        _options.FileSystem.FileExists(envelopeFilePath).Should().BeTrue();

        // Act
        using var innerTransport = new FakeTransport();
        await using var transport = CachingTransport.Create(innerTransport, _options, startWorker: false);

        // Assert
        _options.FileSystem.FileExists(tempFilePath).Should().BeFalse();
        _options.FileSystem.FileExists(envelopeFilePath).Should().BeTrue();
        transport.GetCacheLength().Should().Be(1);
    }

    [Fact]
    public async Task Handle_Oversized_Malformed_Envelopes_Gracefully()
    {
        // Arrange
        var cacheDirectoryPath =
            _options.TryGetProcessSpecificCacheDirectoryPath() ??
            throw new InvalidOperationException("Cache directory or DSN is not set.");
        var processingDirectoryPath = Path.Combine(cacheDirectoryPath, "__processing");
        var fileName = $"{Guid.NewGuid()}.envelope";
        var filePath = Path.Combine(processingDirectoryPath, fileName);

        _options.FileSystem.CreateDirectory(processingDirectoryPath);
        _options.FileSystem.CreateFileForWriting(filePath, out var file);

        // A crash mid-write leaves a file with no header and no newline anywhere in it
        var zeroes = new byte[4 * Envelope.MaxHeaderLineLength];
        file.Write(zeroes, 0, zeroes.Length);
        file.Dispose();

        // Act
        using var innerTransport = new FakeTransport();
        await using var transport = CachingTransport.Create(innerTransport, _options, startWorker: false);
        await transport.FlushAsync(); // Flush the worker to process

        // Assert
        _options.FileSystem.FileExists(filePath).Should().BeFalse();

        var entry = _logger.Entries
            .Should().ContainSingle(x => x.Message.Contains("discarding cached envelope")).Subject;
        entry.Message.Should().Contain("(truncated)");
    }

    [Fact]
    public async Task NonTransientExceptionShouldLog()
    {
        // Arrange
        var innerTransport = Substitute.For<ITransport>();

        innerTransport
            .SendEnvelopeAsync(Arg.Any<Envelope>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromException(new Exception("The Message")));

        await using var transport = CachingTransport.Create(innerTransport, _options, startWorker: false);

        // Act
        using var envelope = Envelope.FromEvent(new SentryEvent());
        await transport.SendEnvelopeAsync(envelope);

        await transport.FlushAsync();

        var message = _logger.Entries
            .Where(x => x.Level == SentryLevel.Error)
            .Select(x => x.RawMessage)
            .Single();

        // Assert
        Assert.Equal("Failed to send cached envelope: {0}, discarding cached envelope. Envelope contents: {1}", message);
    }

    [Fact]
    public async Task DoesNotRetryOnNonTransientExceptions()
    {
        // Arrange
        var innerTransport = Substitute.For<ITransport>();
        var isFailing = true;

        innerTransport
            .SendEnvelopeAsync(Arg.Any<Envelope>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
                // ReSharper disable once AccessToModifiedClosure
                isFailing
                    ? Task.FromException(new InvalidOperationException())
                    : Task.CompletedTask);

        await using var transport = CachingTransport.Create(innerTransport, _options, startWorker: false);

        // Act
        for (var i = 0; i < 3; i++)
        {
            using var envelope = Envelope.FromEvent(new SentryEvent());
            await transport.SendEnvelopeAsync(envelope);
        }

        await transport.FlushAsync();

        // (transport stops failing)
        innerTransport.ClearReceivedCalls();
        isFailing = false;
        await transport.FlushAsync();

        // Assert
        // (0 envelopes retried)
        _ = innerTransport.Received(0).SendEnvelopeAsync(Arg.Any<Envelope>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RecordsDiscardedEventOnNonTransientExceptions()
    {
        // Arrange
        _options.ClientReportRecorder = Substitute.For<IClientReportRecorder>();


        var innerTransport = Substitute.For<ITransport>();
        innerTransport
            .SendEnvelopeAsync(Arg.Any<Envelope>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromException(new InvalidOperationException()));

        await using var transport = CachingTransport.Create(innerTransport, _options, startWorker: false);

        // Act
        using var envelope = Envelope.FromEvent(new SentryEvent());
        await transport.SendEnvelopeAsync(envelope);
        await transport.FlushAsync();

        // Test that we recorded the discarded event
        _options.ClientReportRecorder.Received(1)
            .RecordDiscardedEvent(DiscardReason.CacheOverflow, DataCategory.Error);
    }

    [Fact]
    public async Task RoundtripsClientReports()
    {
        // Arrange
        var timestamp = DateTimeOffset.UtcNow;
        var clock = new MockClock(timestamp);
        var recorder = new ClientReportRecorder(_options, clock);
        _options.ClientReportRecorder = recorder;

        var innerTransport = new FakeTransportWithRecorder(recorder);
        await using var transport = CachingTransport.Create(innerTransport, _options, startWorker: false);

        // Act
        recorder.RecordDiscardedEvent(DiscardReason.BeforeSend, DataCategory.Error);
        using var envelope = Envelope.FromEvent(new SentryEvent());
        await transport.SendEnvelopeAsync(envelope); // should internally generate a client report and write to disk
        var interimClientReport = recorder.GenerateClientReport(); // should be null
        await transport.FlushAsync(); // will read from disk and should send that client report

        // Test that the interim report was null
        Assert.Null(interimClientReport);

        // Test that we actually sent the discarded event
        var clientReport = new ClientReport(timestamp,
            new Dictionary<DiscardReasonWithCategory, int>
            {
                {DiscardReason.BeforeSend.WithCategory(DataCategory.Error), 1}
            }
        );
        var expected = await EnvelopeItem.FromClientReport(clientReport).Payload.SerializeToStringAsync(_logger);

        var envelopeSent = innerTransport.GetSentEnvelopes().Single();
        var envelopeItem = envelopeSent.Items.Single(x => x.TryGetType() == "client_report");
        var actual = await envelopeItem.Payload.SerializeToStringAsync(_logger);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task RestoresDiscardedEventCounts()
    {
        // Arrange
        var recorder = (ClientReportRecorder)_options.ClientReportRecorder;
        var innerTransport = new FakeTransportWithRecorder(recorder);
        await using var transport = CachingTransport.Create(innerTransport, _options,
            startWorker: false, failStorage: true);

        // some arbitrary discarded events ahead of time
        recorder.RecordDiscardedEvent(DiscardReason.BeforeSend, DataCategory.Attachment);
        recorder.RecordDiscardedEvent(DiscardReason.EventProcessor, DataCategory.Error);
        recorder.RecordDiscardedEvent(DiscardReason.EventProcessor, DataCategory.Error);
        recorder.RecordDiscardedEvent(DiscardReason.QueueOverflow, DataCategory.Security);
        recorder.RecordDiscardedEvent(DiscardReason.QueueOverflow, DataCategory.Security);
        recorder.RecordDiscardedEvent(DiscardReason.QueueOverflow, DataCategory.Security);

        // Act
        await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            using var envelope = Envelope.FromEvent(new SentryEvent());
            await transport.SendEnvelopeAsync(envelope); // will fail, since we set failStorage to true
        });

        // Assert
        recorder.DiscardedEvents.Should().BeEquivalentTo(new Dictionary<DiscardReasonWithCategory, int>
        {
            // These are the original items recorded.  They should still be there.
            {DiscardReason.BeforeSend.WithCategory(DataCategory.Attachment), 1},
            {DiscardReason.EventProcessor.WithCategory(DataCategory.Error), 2},
            {DiscardReason.QueueOverflow.WithCategory(DataCategory.Security), 3}
        });
    }

    public static IEnumerable<object[]> NetworkTestData =>
        new List<object[]>
        {
            new object[] {new HttpRequestException(null)},
            new object[] {new WebException(null)},
            new object[] {new IOException(null)},
            new object[] {new SocketException()}
        };

    [Theory]
    [MemberData(nameof(NetworkTestData))]
    public async Task TestNetworkException(Exception exception)
    {
        // Arrange - network unavailable
        var pingHost = Substitute.For<IPing>();
        pingHost.IsAvailableAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(true));
        _options.NetworkStatusListener = new PollingNetworkStatusListener(() => pingHost);

        var receivedException = new Exception();
        var innerTransport = Substitute.For<ITransport>();

        innerTransport
            .SendEnvelopeAsync(Arg.Any<Envelope>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromException(exception));

        await using var transport = CachingTransport.Create(innerTransport, _options, startWorker: false);

        using var envelope = Envelope.FromEvent(new SentryEvent());
        await transport.SendEnvelopeAsync(envelope);

        try
        {
            // Act
            await transport.FlushAsync();
        }
        catch (Exception he)
        {
            receivedException = he;
        }

        // Assert
        receivedException.Should().Be(exception);
        var files = _options.FileSystem.EnumerateFiles(_options.CacheDirectoryPath!, "*", SearchOption.AllDirectories).ToArray();
        files.Should().NotBeEmpty();

        // Arrange - network recovery
        innerTransport.ClearReceivedCalls();
        innerTransport
            .SendEnvelopeAsync(Arg.Any<Envelope>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.CompletedTask);

        // Act
        await transport.FlushAsync();

        // Assert
        receivedException.Should().Be(exception);
        files = _options.FileSystem.EnumerateFiles(_options.CacheDirectoryPath, "*", SearchOption.AllDirectories).ToArray();
        files.Should().NotContain(file => file.Contains("__processing", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task TransportSendsWithoutWaitingWhenNetworkIsOnline()
    {
        // Arrange
        var listener = Substitute.For<INetworkStatusListener>();
        listener.Online.Returns(true);
        listener.WaitForNetworkOnlineAsync(Arg.Any<CancellationToken>())
            .Throws(new Exception("We should not be waiting for the network status if we know it's online."));

        _options.NetworkStatusListener = listener;

        using var innerTransport = new FakeTransport();
        await using var transport = CachingTransport.Create(innerTransport, _options, startWorker: false);

        // Act
        using var envelope = Envelope.FromEvent(new SentryEvent());
        await transport.SendEnvelopeAsync(envelope);
        await transport.FlushAsync();

        // Assert
        var envelopes = innerTransport.GetSentEnvelopes();
        envelopes.Should().NotBeEmpty();
    }

    [Fact]
    public async Task TransportPausesWhenNetworkIsOffline()
    {
        // Arrange
        var waitingForNetwork = new TaskCompletionSource<bool>();
        var listener = Substitute.For<INetworkStatusListener>();
        listener.Online.Returns(false);
        listener.WaitForNetworkOnlineAsync(Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                waitingForNetwork.SetResult(true);
                return Task.Delay(Timeout.Infinite, callInfo.Arg<CancellationToken>());
            });

        _options.NetworkStatusListener = listener;

        using var innerTransport = new FakeTransport();
        await using var transport = CachingTransport.Create(innerTransport, _options, startWorker: false);
        using var cts = new CancellationTokenSource();
        try
        {
            _ = Task.Run(async () =>
            {
                // Wait for the caching transport to pause waiting for a network connection.
                // Then do the assertions while we're paused.
                await waitingForNetwork.Task;

                // Assert
                // ReSharper disable AccessToDisposedClosure
                var envelopes = innerTransport.GetSentEnvelopes();
                envelopes.Should().BeEmpty();
                cts.Cancel();
                // ReSharper restore AccessToDisposedClosure
            }, cts.Token);

            // Act
            using var envelope = Envelope.FromEvent(new SentryEvent());
            await transport.SendEnvelopeAsync(envelope, cts.Token);
            await transport.FlushAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            // This is anticipated but caused by the test, so no need to assert it.
        }
    }

    [Fact]
    public async Task TransportResumesWhenNetworkComesBackOnline()
    {
        // Arrange
        var online = false;
        var listener = Substitute.For<INetworkStatusListener>();
        listener.Online.Returns(_ => online);
        listener.WaitForNetworkOnlineAsync(Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                online = true;
                return Task.CompletedTask;
            });

        _options.NetworkStatusListener = listener;

        using var innerTransport = new FakeTransport();
        await using var transport = CachingTransport.Create(innerTransport, _options, startWorker: false);

        // Act
        using var envelope = Envelope.FromEvent(new SentryEvent());
        await transport.SendEnvelopeAsync(envelope);
        await transport.FlushAsync();

        // Assert
        var envelopes = innerTransport.GetSentEnvelopes();
        envelopes.Should().NotBeEmpty();
    }

    [Theory]
    [MemberData(nameof(NetworkTestData))]
    public async Task Create_SendingStartupCrashFailsOnNetwork_StopsWaiting(Exception exception)
    {
        // Arrange
        await CacheEnvelopeFromPreviousSessionAsync();
        CrashOnStartup();

        var innerTransport = Substitute.For<ITransport>();
        innerTransport
            .SendEnvelopeAsync(Arg.Any<Envelope>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromException(exception));

        // Act
        await using var transport = CachingTransport.Create(innerTransport, _options);

        // Assert
        _logger.Entries.Should().Contain(x => x.RawMessage == "No longer waiting for the cache to flush. Resuming initialization.");
        await innerTransport.Received(1).SendEnvelopeAsync(Arg.Any<Envelope>(), Arg.Any<CancellationToken>());
        GetAllCachedFiles().Should().ContainSingle();
    }

    [Fact]
    public async Task Create_StartupCrashWhileNetworkIsOffline_StopsWaiting()
    {
        // Arrange
        await CacheEnvelopeFromPreviousSessionAsync();
        CrashOnStartup();

        var listener = Substitute.For<INetworkStatusListener>();
        listener.Online.Returns(false);
        listener.WaitForNetworkOnlineAsync(Arg.Any<CancellationToken>())
            .Returns(callInfo => Task.Delay(Timeout.Infinite, callInfo.Arg<CancellationToken>()));
        _options.NetworkStatusListener = listener;

        using var innerTransport = new FakeTransport();

        // Act
        await using var transport = CachingTransport.Create(innerTransport, _options);

        // Assert
        _logger.Entries.Should().Contain(x => x.RawMessage == "No longer waiting for the cache to flush. Resuming initialization.");
        innerTransport.GetSentEnvelopes().Should().BeEmpty();
        GetAllCachedFiles().Should().ContainSingle();
    }

    [Fact]
    public async Task Create_AfterStartupCrash_WaitsUntilCacheIsFlushed()
    {
        // Arrange
        await CacheEnvelopeFromPreviousSessionAsync();
        await CacheEnvelopeFromPreviousSessionAsync();
        CrashOnStartup();
        _options.InitCacheFlushTimeout = TimeSpan.Zero;

        var innerTransport = Substitute.For<ITransport>();
        innerTransport
            .SendEnvelopeAsync(Arg.Any<Envelope>(), Arg.Any<CancellationToken>())
            .Returns(async _ => await Task.Yield());

        // Act
        await using var transport = CachingTransport.Create(innerTransport, _options);

        // Assert
        GetAllCachedFiles().Should().BeEmpty();
    }

    [Fact]
    public async Task Create_SendingStartupCrashTakesTooLong_WaitsAtMostFiveSeconds()
    {
        // Arrange
        await CacheEnvelopeFromPreviousSessionAsync();
        CrashOnStartup();
        _options.InitCacheFlushTimeout = TimeSpan.FromSeconds(30);

        using var sendingStarted = new ManualResetEventSlim();
        using var sendingCompleted = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var innerTransport = GetTransportSendingUntil(sendingCompleted.Token);
        innerTransport
            .When(x => x.SendEnvelopeAsync(Arg.Any<Envelope>(), Arg.Any<CancellationToken>()))
            .Do(_ => sendingStarted.Set());

        TimeSpan? waitedAtMost = null;
        bool TimeOutWhileSending(TimeSpan timeout, CancellationToken _)
        {
            waitedAtMost = timeout;
            sendingStarted.Wait(sendingCompleted.Token);
            return false;
        }

        // Act
        await using var transport = CachingTransport.Create(innerTransport, _options,
            waitForCacheFlush: TimeOutWhileSending);

        // Assert
        waitedAtMost.Should().Be(TimeSpan.FromSeconds(5));

        // The cache is still flushed in the background
        sendingCompleted.Cancel();
        await transport.FlushAsync();
        GetAllCachedFiles().Should().BeEmpty();
    }

    [Fact]
    public async Task Create_NoStartupCrash_DoesNotWaitForCache()
    {
        // Arrange
        await CacheEnvelopeFromPreviousSessionAsync();
        _options.InitCacheFlushTimeout = TimeSpan.FromSeconds(30);

        var waited = false;

        // Act
        await using var transport = CachingTransport.Create(Substitute.For<ITransport>(), _options,
            waitForCacheFlush: (_, _) => waited = true);

        // Assert
        waited.Should().BeFalse();
    }

    [Fact]
    public async Task Create_SecondTimeAfterStartupCrash_DoesNotWaitForCache()
    {
        // Arrange
        CrashOnStartup();
        await using (CachingTransport.Create(Substitute.For<ITransport>(), _options))
        {
        }
        await CacheEnvelopeFromPreviousSessionAsync();

        var waited = false;

        // Act
        await using var transport = CachingTransport.Create(Substitute.For<ITransport>(), _options,
            waitForCacheFlush: (_, _) => waited = true);

        // Assert
        waited.Should().BeFalse();
    }

    private void CrashOnStartup()
    {
        _options.StartupCrashMarker.StartDetection();
        _options.StartupCrashMarker.WriteIfStartupCrash();
    }

    private static ITransport GetTransportSendingUntil(CancellationToken sendingCompleted)
    {
        var transport = Substitute.For<ITransport>();
        transport
            .SendEnvelopeAsync(Arg.Any<Envelope>(), Arg.Any<CancellationToken>())
            .Returns(async callInfo =>
            {
                var transportDisposed = callInfo.Arg<CancellationToken>();
                using var sending = CancellationTokenSource.CreateLinkedTokenSource(sendingCompleted, transportDisposed);
                await Task.WhenAny(Task.Delay(Timeout.Infinite, sending.Token));
                transportDisposed.ThrowIfCancellationRequested();
            });
        return transport;
    }

    private async Task CacheEnvelopeFromPreviousSessionAsync()
    {
        await using var transport = CachingTransport.Create(Substitute.For<ITransport>(), _options, startWorker: false);
        using var envelope = Envelope.FromEvent(new SentryEvent());
        await transport.SendEnvelopeAsync(envelope);
    }

    private string[] GetAllCachedFiles() =>
        _options.FileSystem.EnumerateFiles(_options.CacheDirectoryPath!, "*", SearchOption.AllDirectories).ToArray();

    [Fact]
    public async Task FlushAsync_RejectedByServer_DiscardsEnvelope()
    {
        // Arrange
        var listener = Substitute.For<INetworkStatusListener>();
        listener.Online.Returns(_ => true);

        _options.NetworkStatusListener = listener;
        _options.ClientReportRecorder = Substitute.For<IClientReportRecorder>();

        using var envelope = Envelope.FromEvent(new SentryEvent());

        var innerTransport = Substitute.For<ITransport>();
        innerTransport.SendEnvelopeAsync(Arg.Any<Envelope>(), Arg.Any<CancellationToken>())
            .Returns(_ => throw new SocketException(32 /* Bad pipe exception */));
        await using var transport = CachingTransport.Create(innerTransport, _options, startWorker: false);

        // Act
        await transport.SendEnvelopeAsync(envelope);
        await transport.FlushAsync();

        // Assert
        foreach (var item in envelope.Items)
        {
            _options.ClientReportRecorder.Received(1)
                .RecordDiscardedEvent(DiscardReason.BufferOverflow, item.DataCategory);
        }
    }

    [Fact]
    public async Task FlushAsync_CancelledWhileAnotherFlushIsSending_NextFlushWaitsForIt()
    {
        // Arrange
        var firstSendStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondSendStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirstSend = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sendCount = 0;

        var innerTransport = Substitute.For<ITransport>();
        innerTransport.SendEnvelopeAsync(Arg.Any<Envelope>(), Arg.Any<CancellationToken>())
            .Returns(async _ =>
            {
                if (Interlocked.Increment(ref sendCount) == 1)
                {
                    firstSendStarted.SetResult(true);
                    await releaseFirstSend.Task;
                }
                else
                {
                    secondSendStarted.TrySetResult(true);
                }
            });

        await using var transport = CachingTransport.Create(innerTransport, _options, startWorker: false);

        using var firstEnvelope = Envelope.FromEvent(new SentryEvent());
        await transport.SendEnvelopeAsync(firstEnvelope);
        var firstFlush = transport.FlushAsync();
        await firstSendStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        using var secondEnvelope = Envelope.FromEvent(new SentryEvent());
        await transport.SendEnvelopeAsync(secondEnvelope);

        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => transport.FlushAsync(timeout.Token));

        // Act
        var nextFlush = transport.FlushAsync();
        await Task.WhenAny(secondSendStarted.Task, Task.Delay(TimeSpan.FromMilliseconds(500)));
        var sentConcurrently = secondSendStarted.Task.IsCompleted;

        releaseFirstSend.SetResult(true);
        await Task.WhenAll(firstFlush, nextFlush).WaitAsync(TimeSpan.FromSeconds(5));

        // Assert
        sentConcurrently.Should().BeFalse();
        sendCount.Should().Be(2);
    }

    [Fact]
    public async Task DoesntWriteSentAtHeaderToCacheFile()
    {
        // Arrange
        _options.FileSystem = new FakeFileSystem(); // Keeps file write operations in memory instead of writing to disk

        var innerTransport = Substitute.For<ITransport>();
        await using var transport = CachingTransport.Create(innerTransport, _options, startWorker: false);

        using var envelope = Envelope.FromEvent(new SentryEvent());

        // Act
        await transport.SendEnvelopeAsync(envelope);

        // Assert
        var filePath = _options.FileSystem
            .EnumerateFiles(_options.CacheDirectoryPath!, "*", SearchOption.AllDirectories)
            .Single();

        var contents = _options.FileSystem.ReadAllTextFromFile(filePath);
        Assert.DoesNotContain("sent_at", contents);
    }
}
