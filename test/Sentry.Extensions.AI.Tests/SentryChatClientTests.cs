using Microsoft.Extensions.AI;

namespace Sentry.Extensions.AI.Tests;

public class SentryChatClientTests : IDisposable
{
    private class Fixture
    {
        public SentryOptions Options { get; }
        public IHub Hub { get; }
        public ActivitySource Source { get; } = SentryAIActivitySource.CreateSource();
        public IChatClient InnerClient { get; } = Substitute.For<IChatClient>();

        public Fixture()
        {
            Options = new SentryOptions
            {
                Dsn = ValidDsn,
                TracesSampleRate = 1.0,
            };

            Hub = new Hub(Options);
        }

        public SentryChatClient GetSut(Action<SentryAIOptions>? configure = null) =>
            new(Source, Hub, InnerClient, configure);
    }

    private readonly Fixture _fixture = new();

    public void Dispose()
    {
        ((Hub)_fixture.Hub).Dispose();
    }

    [Fact]
    public async Task CompleteAsync_CallsInnerClient_AndSetsData()
    {
        // Arrange
        var transaction = _fixture.Hub.StartTransaction("test-nonstreaming", "test");
        _fixture.Hub.ConfigureScope(scope => scope.Transaction = transaction);

        var message = new ChatMessage(ChatRole.Assistant, "ok");
        var chatResponse = new ChatResponse(message);

        _fixture.InnerClient.GetResponseAsync(Arg.Any<IList<ChatMessage>>(), Arg.Any<ChatOptions>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(chatResponse));
        var sentryChatClient = _fixture.GetSut();

        // Act
        var res = await sentryChatClient.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")]);

        // Assert
        Assert.Equal([message], res.Messages);
        await _fixture.InnerClient.Received(1).GetResponseAsync(Arg.Any<IList<ChatMessage>>(), Arg.Any<ChatOptions>(),
            Arg.Any<CancellationToken>());

        var chatSpan = transaction.Spans.FirstOrDefault(s => s.Operation == SentryAIConstants.SpanAttributes.ChatOperation);
        var agentSpan = transaction.Spans.FirstOrDefault(s => s.Operation == SentryAIConstants.SpanAttributes.InvokeAgentOperation);

        Assert.NotNull(chatSpan);
        Assert.True(chatSpan.IsFinished);
        Assert.Equal(SpanStatus.Ok, chatSpan.Status);
        Assert.Equal(SentryAIConstants.SpanOperations.Chat, chatSpan.Data[SentryAIConstants.SpanAttributes.OperationName]);
        Assert.Equal("ok", chatSpan.Data[SentryAIConstants.SpanAttributes.ResponseText]);
        Assert.True(chatSpan.Data.ContainsKey(SentryAIConstants.SpanAttributes.RequestMessages));

        Assert.NotNull(agentSpan);
        Assert.True(agentSpan.IsFinished);
        Assert.Equal(SpanStatus.Ok, agentSpan.Status);
        Assert.Equal(SentryAIConstants.SpanOperations.InvokeAgent, agentSpan.Data[SentryAIConstants.SpanAttributes.OperationName]);
    }

    [Fact]
    public async Task CompleteAsync_HandlesErrors_AndFinishesSpanWithException()
    {
        // Arrange
        var transaction = _fixture.Hub.StartTransaction("test-nonstreaming", "test");
        _fixture.Hub.ConfigureScope(scope => scope.Transaction = transaction);
        // Simulate FunctionInvokingChatClient's Activity
        var listener = SentryAIActivityListener.CreateListener(_fixture.Hub);
        var activity = _fixture.Source.StartActivity(SentryAIConstants.FICCActivityNames[0]);
        var sentryChatClient = _fixture.GetSut();
        var chatClientOption = new ChatOptions
        {
            Tools = []
        };
        var expectedException = new InvalidOperationException("Streaming failed");

        _fixture.InnerClient.GetResponseAsync(Arg.Any<IList<ChatMessage>>(), Arg.Any<ChatOptions>(), Arg.Any<CancellationToken>())
            .Throws(expectedException);

        // Act
        var res = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await sentryChatClient.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")], chatClientOption));
        activity?.Stop();
        listener.Dispose();

        // Assert
        Assert.Equal(expectedException.Message, res.Message);
        var spans = transaction.Spans;
        var chatSpan = spans.FirstOrDefault(s => s.Operation == SentryAIConstants.SpanAttributes.ChatOperation);
        var agentSpan = spans.FirstOrDefault(s => s.Operation == SentryAIConstants.SpanAttributes.InvokeAgentOperation);

        Assert.NotNull(chatSpan);
        Assert.Equal(SpanStatus.InternalError, chatSpan.Status);
        Assert.True(chatSpan.IsFinished);
        Assert.Equal(SentryAIConstants.SpanOperations.Chat, chatSpan.Data[SentryAIConstants.SpanAttributes.OperationName]);

        Assert.NotNull(agentSpan);
        Assert.True(agentSpan.IsFinished);
        Assert.Equal(SpanStatus.InternalError, agentSpan.Status);
        Assert.Equal(SentryAIConstants.SpanOperations.InvokeAgent, agentSpan.Data[SentryAIConstants.SpanAttributes.OperationName]);
    }

    [Fact]
    public async Task CompleteStreamingAsync_CallsInnerClient_AndSetsSpanData()
    {
        // Arrange
        var transaction = _fixture.Hub.StartTransaction("test-streaming", "test");
        _fixture.Hub.ConfigureScope(scope => scope.Transaction = transaction);

        _fixture.InnerClient.GetStreamingResponseAsync(Arg.Any<IList<ChatMessage>>(), Arg.Any<ChatOptions>(),
                Arg.Any<CancellationToken>())
            .Returns(CreateTestStreamingUpdatesAsync());
        var sentryChatClient = _fixture.GetSut();
        var results = new List<ChatResponseUpdate>();

        // Act
        await foreach (var update in sentryChatClient.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "hi")]))
        {
            results.Add(update);
        }

        // Assert
        _fixture.InnerClient.Received(1).GetStreamingResponseAsync(Arg.Any<IList<ChatMessage>>(), Arg.Any<ChatOptions>(),
            Arg.Any<CancellationToken>());
        Assert.Equal(2, results.Count);
        Assert.Equal("Hello", results[0].Text);
        Assert.Equal(" World!", results[1].Text);

        var spans = transaction.Spans;
        var chatSpan = spans.FirstOrDefault(s => s.Operation == SentryAIConstants.SpanAttributes.ChatOperation);
        var agentSpan = spans.FirstOrDefault(s => s.Operation == SentryAIConstants.SpanAttributes.InvokeAgentOperation);

        Assert.NotNull(chatSpan);
        Assert.True(chatSpan.IsFinished);
        Assert.Equal(SpanStatus.Ok, chatSpan.Status);
        Assert.Equal(SentryAIConstants.SpanOperations.Chat, chatSpan.Data[SentryAIConstants.SpanAttributes.OperationName]);
        Assert.Equal("Hello World!", chatSpan.Data[SentryAIConstants.SpanAttributes.ResponseText]);

        Assert.NotNull(agentSpan);
        Assert.True(agentSpan.IsFinished);
        Assert.Equal(SpanStatus.Ok, agentSpan.Status);
        Assert.Equal(SentryAIConstants.SpanOperations.InvokeAgent, agentSpan.Data[SentryAIConstants.SpanAttributes.OperationName]);
    }

    [Fact]
    public async Task CompleteStreamingAsync_HandlesErrors_AndFinishesSpanWithException()
    {
        // Arrange
        var transaction = _fixture.Hub.StartTransaction("test-streaming-error", "test");
        _fixture.Hub.ConfigureScope(scope => scope.Transaction = transaction);

        var expectedException = new InvalidOperationException("Streaming failed");
        _fixture.InnerClient.GetStreamingResponseAsync(Arg.Any<IList<ChatMessage>>(), Arg.Any<ChatOptions>(),
                Arg.Any<CancellationToken>())
            .Returns(CreateFailingStreamingUpdatesAsync(expectedException));
        var sentryChatClient = _fixture.GetSut();
        var results = new List<ChatResponseUpdate>();

        // Act
        var actualException = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (var update in sentryChatClient.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "hi")]))
            {
                results.Add(update);
            }
            throw new UnreachableException("Should not reach here due to exception.");
        });

        // Assert
        Assert.Equal(expectedException.Message, actualException.Message);
        var result = Assert.Single(results);
        Assert.Equal("Hello", result.Text);

        var chatSpan = transaction.Spans.FirstOrDefault(s => s.Operation == SentryAIConstants.SpanAttributes.ChatOperation);
        var agentSpan = transaction.Spans.FirstOrDefault(s => s.Operation == SentryAIConstants.SpanAttributes.InvokeAgentOperation);

        Assert.NotNull(chatSpan);
        Assert.True(chatSpan.IsFinished);
        Assert.Equal(SpanStatus.InternalError, chatSpan.Status);
        Assert.Equal(SentryAIConstants.SpanOperations.Chat, chatSpan.Data[SentryAIConstants.SpanAttributes.OperationName]);

        Assert.NotNull(agentSpan);
        Assert.True(agentSpan.IsFinished);
        Assert.Equal(SpanStatus.InternalError, agentSpan.Status);
        Assert.Equal(SentryAIConstants.SpanOperations.InvokeAgent, agentSpan.Data[SentryAIConstants.SpanAttributes.OperationName]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ToolLoop_AgentSpanAccumulatesTokenUsageOfAllChatCalls(bool streaming)
    {
        // Arrange
        var transaction = _fixture.Hub.StartTransaction("test-tool-loop", "test");
        _fixture.Hub.ConfigureScope(scope => scope.Transaction = transaction);
        // Simulate FunctionInvokingChatClient's Activity
        using var listener = SentryAIActivityListener.CreateListener(_fixture.Hub);
        using var activity = _fixture.Source.StartActivity(SentryAIConstants.FICCActivityNames[0]);
        var sentryChatClient = _fixture.GetSut();
        var chatOptions = new ChatOptions { Tools = [] };

        static ChatResponse Response(long input, long output) => new(new ChatMessage(ChatRole.Assistant, "ok"))
        {
            Usage = new UsageDetails { InputTokenCount = input, OutputTokenCount = output }
        };
        var first = Response(100, 10);
        var second = Response(200, 20);

        _fixture.InnerClient.GetResponseAsync(Arg.Any<IList<ChatMessage>>(), Arg.Any<ChatOptions>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(first), Task.FromResult(second));
        _fixture.InnerClient.GetStreamingResponseAsync(Arg.Any<IList<ChatMessage>>(), Arg.Any<ChatOptions>(), Arg.Any<CancellationToken>())
            .Returns(CreateStreamingUpdatesAsync(first), CreateStreamingUpdatesAsync(second));

        // Act
        for (var i = 0; i < 2; i++)
        {
            if (streaming)
            {
                await foreach (var _ in sentryChatClient.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "hi")], chatOptions))
                {
                }
            }
            else
            {
                await sentryChatClient.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")], chatOptions);
            }
        }
        activity!.Stop();

        // Assert
        var agentSpan = Assert.Single(transaction.Spans, s => s.Operation == SentryAIConstants.SpanAttributes.InvokeAgentOperation);
        Assert.Equal(300L, agentSpan.Data[SentryAIConstants.SpanAttributes.UsageInputTokens]);
        Assert.Equal(30L, agentSpan.Data[SentryAIConstants.SpanAttributes.UsageOutputTokens]);
        Assert.Equal(330L, agentSpan.Data[SentryAIConstants.SpanAttributes.UsageTotalTokens]);

        var chatSpans = transaction.Spans.Where(s => s.Operation == SentryAIConstants.SpanAttributes.ChatOperation);
        Assert.Equal([110L, 220L], chatSpans.Select(s => (long)s.Data[SentryAIConstants.SpanAttributes.UsageTotalTokens]!).OrderBy(x => x));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ToolLoop_ChatCallWithoutTools_ReusesAgentSpan(bool streaming, bool afterCallWithTools)
    {
        // Arrange
        var transaction = _fixture.Hub.StartTransaction("test-tool-loop", "test");
        _fixture.Hub.ConfigureScope(scope => scope.Transaction = transaction);
        using var ficcActivity = SentryInstrumentedFunctionTests.StartFICCActivity(_fixture.Hub);
        _fixture.InnerClient.GetResponseAsync(Arg.Any<IList<ChatMessage>>(), Arg.Any<ChatOptions>(), Arg.Any<CancellationToken>())
            .Returns(new ChatResponse(new ChatMessage(ChatRole.Assistant, "ok")));
        _fixture.InnerClient.GetStreamingResponseAsync(Arg.Any<IList<ChatMessage>>(), Arg.Any<ChatOptions>(), Arg.Any<CancellationToken>())
            .Returns(_ => CreateTestStreamingUpdatesAsync());
        var sentryChatClient = _fixture.GetSut();
        ChatOptions?[] calls = afterCallWithTools ? [new ChatOptions { Tools = [] }, null] : [null];

        // Act
        foreach (var chatOptions in calls)
        {
            if (streaming)
            {
                await foreach (var _ in sentryChatClient.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "hi")], chatOptions))
                {
                }
            }
            else
            {
                await sentryChatClient.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")], chatOptions);
            }
        }

        // Assert
        var agentSpan = transaction.Spans.Should()
            .ContainSingle(s => s.Operation == SentryAIConstants.SpanAttributes.InvokeAgentOperation).Subject;
        agentSpan.IsFinished.Should().BeFalse("the activity listener finishes it when the tool loop ends");
        var chatSpans = transaction.Spans.Where(s => s.Operation == SentryAIConstants.SpanAttributes.ChatOperation).ToList();
        chatSpans.Should().HaveCount(calls.Length);
        chatSpans.Should().AllSatisfy(s => s.ParentSpanId.Should().Be(agentSpan.SpanId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ToolLoop_OtherClientCalled_StartsSeparateAgentSpan(bool withTools)
    {
        // Arrange
        var transaction = _fixture.Hub.StartTransaction("test-tool-loop", "test");
        _fixture.Hub.ConfigureScope(scope => scope.Transaction = transaction);
        using var ficcActivity = SentryInstrumentedFunctionTests.StartFICCActivity(_fixture.Hub);
        _fixture.InnerClient.GetResponseAsync(Arg.Any<IList<ChatMessage>>(), Arg.Any<ChatOptions>(), Arg.Any<CancellationToken>())
            .Returns(new ChatResponse(new ChatMessage(ChatRole.Assistant, "ok")));
        var loopClient = _fixture.GetSut();
        var clientUsedByTool = _fixture.GetSut();
        await loopClient.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")], new ChatOptions { Tools = [] });
        var loopOptions = ficcActivity.GetAIOptions();

        // Act
        await clientUsedByTool.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")],
            withTools ? new ChatOptions { Tools = [] } : null);

        // Assert
        var loopSpan = ficcActivity.GetFICCSpan()!;
        var toolAgentSpan = transaction.Spans.Should().ContainSingle(s =>
            s.Operation == SentryAIConstants.SpanAttributes.InvokeAgentOperation && s.SpanId != loopSpan.SpanId).Subject;
        toolAgentSpan.IsFinished.Should().BeTrue();
        loopSpan.IsFinished.Should().BeFalse();
        ficcActivity.GetAIOptions().Should().BeSameAs(loopOptions);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ToolLoop_ContinuesAfterFailedChatCall_AgentSpanStaysOpenAndRecovers(bool streaming)
    {
        // Arrange
        var transaction = _fixture.Hub.StartTransaction("test-tool-loop", "test");
        _fixture.Hub.ConfigureScope(scope => scope.Transaction = transaction);
        using var ficcActivity = SentryInstrumentedFunctionTests.StartFICCActivity(_fixture.Hub);
        var agentSpan = ficcActivity.GetFICCSpan()!;
        _fixture.InnerClient.GetResponseAsync(Arg.Any<IList<ChatMessage>>(), Arg.Any<ChatOptions>(), Arg.Any<CancellationToken>())
            .Returns(
                Task.FromException<ChatResponse>(new InvalidOperationException("Failed in a tool")),
                Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "ok"))));
        _fixture.InnerClient.GetStreamingResponseAsync(Arg.Any<IList<ChatMessage>>(), Arg.Any<ChatOptions>(), Arg.Any<CancellationToken>())
            .Returns(
                CreateFailingStreamingUpdatesAsync(new InvalidOperationException("Failed in a tool")),
                CreateTestStreamingUpdatesAsync());
        var sentryChatClient = _fixture.GetSut();

        // Act
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            GetResponseAsync(sentryChatClient, streaming, options: null));
        var statusAfterFailure = agentSpan.Status;
        var finishedAfterFailure = agentSpan.IsFinished;
        await GetResponseAsync(sentryChatClient, streaming, new ChatOptions { Tools = [] });

        // Assert
        statusAfterFailure.Should().Be(SpanStatus.InternalError);
        finishedAfterFailure.Should().BeFalse();
        agentSpan.Status.Should().Be(SpanStatus.Ok);
        agentSpan.IsFinished.Should().BeFalse();
    }

    [Fact]
    public async Task ToolLoop_ParallelChatCalls_AgentSpanCountsAllTokens()
    {
        // Arrange
        var transaction = _fixture.Hub.StartTransaction("test-tool-loop", "test");
        _fixture.Hub.ConfigureScope(scope => scope.Transaction = transaction);
        using var ficcActivity = SentryInstrumentedFunctionTests.StartFICCActivity(_fixture.Hub);
        _fixture.InnerClient.GetResponseAsync(Arg.Any<IList<ChatMessage>>(), Arg.Any<ChatOptions>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.Run(() => new ChatResponse(new ChatMessage(ChatRole.Assistant, "ok"))
            {
                Usage = new UsageDetails { InputTokenCount = 1, OutputTokenCount = 1 }
            }));
        var sentryChatClient = _fixture.GetSut();
        const int calls = 200;

        // Act
        await Task.WhenAll(Enumerable.Range(0, calls).Select(_ =>
            Task.Run(() => sentryChatClient.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")]))));

        // Assert
        var agentSpan = ficcActivity.GetFICCSpan()!;
        agentSpan.Data[SentryAIConstants.SpanAttributes.UsageInputTokens].Should().Be((long)calls);
        agentSpan.Data[SentryAIConstants.SpanAttributes.UsageOutputTokens].Should().Be((long)calls);
    }

    [Fact]
    public async Task ToolLoop_ChatCallInChildActivity_DoesNotFinishAgentSpan()
    {
        // Arrange
        var transaction = _fixture.Hub.StartTransaction("test-tool-loop", "test");
        _fixture.Hub.ConfigureScope(scope => scope.Transaction = transaction);
        using var ficcActivity = SentryInstrumentedFunctionTests.StartFICCActivity(_fixture.Hub);
        _fixture.InnerClient.GetResponseAsync(Arg.Any<IList<ChatMessage>>(), Arg.Any<ChatOptions>(), Arg.Any<CancellationToken>())
            .Returns(new ChatResponse(new ChatMessage(ChatRole.Assistant, "ok")));
        var sentryChatClient = _fixture.GetSut();

        // Act
        using (new Activity("chat").Start())
        {
            await sentryChatClient.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")], new ChatOptions { Tools = [] });
        }

        // Assert
        ficcActivity.GetFICCSpan()!.IsFinished.Should().BeFalse();
    }

    [Fact]
    public async Task CompleteAsync_WithToolsOutsideToolLoop_StartsAgentSpanFromHub()
    {
        // Arrange
        var transaction = _fixture.Hub.StartTransaction("test-nonstreaming", "test");
        _fixture.Hub.ConfigureScope(scope => scope.Transaction = transaction);
        _fixture.InnerClient.GetResponseAsync(Arg.Any<IList<ChatMessage>>(), Arg.Any<ChatOptions>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "ok"))));
        var sentryChatClient = _fixture.GetSut();
        var chatOptions = new ChatOptions { Tools = [AIFunctionFactory.Create(() => "result", "TestFunction")] };

        // Act
        await sentryChatClient.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")], chatOptions);

        // Assert
        var agentSpan = transaction.Spans.Single(s => s.Operation == SentryAIConstants.SpanAttributes.InvokeAgentOperation);
        var chatSpan = transaction.Spans.Single(s => s.Operation == SentryAIConstants.SpanAttributes.ChatOperation);
        agentSpan.IsFinished.Should().BeTrue();
        chatSpan.ParentSpanId.Should().Be(agentSpan.SpanId);
    }

    [Fact]
    public async Task CompleteAsync_DataCollectionGenAIDisabled_DoesNotRecordContent()
    {
        // Arrange
        _fixture.Options.ConfigureDataCollection(DisableGenAI);
        var transaction = _fixture.Hub.StartTransaction("test-nonstreaming", "test");
        _fixture.Hub.ConfigureScope(scope => scope.Transaction = transaction);
        _fixture.InnerClient.GetResponseAsync(Arg.Any<IList<ChatMessage>>(), Arg.Any<ChatOptions>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "ok"))));
        var sentryChatClient = _fixture.GetSut();

        // Act
        await sentryChatClient.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")]);

        // Assert
        var aiSpans = transaction.Spans.Where(s => s.Operation is SentryAIConstants.SpanAttributes.ChatOperation
            or SentryAIConstants.SpanAttributes.InvokeAgentOperation).ToList();
        aiSpans.Should().HaveCount(2);
        aiSpans.Should().AllSatisfy(span =>
        {
            span.Data.Should().NotContainKey(SentryAIConstants.SpanAttributes.RequestMessages);
            span.Data.Should().NotContainKey(SentryAIConstants.SpanAttributes.ResponseText);
            span.Data.Should().ContainKey(SentryAIConstants.SpanAttributes.UsageTotalTokens);
        });
    }

    [Fact]
    public async Task CompleteStreamingAsync_DataCollectionGenAIDisabled_DoesNotRecordContent()
    {
        // Arrange
        _fixture.Options.ConfigureDataCollection(DisableGenAI);
        var transaction = _fixture.Hub.StartTransaction("test-streaming", "test");
        _fixture.Hub.ConfigureScope(scope => scope.Transaction = transaction);
        _fixture.InnerClient.GetStreamingResponseAsync(Arg.Any<IList<ChatMessage>>(), Arg.Any<ChatOptions>(),
                Arg.Any<CancellationToken>())
            .Returns(CreateTestStreamingUpdatesAsync());
        var sentryChatClient = _fixture.GetSut();

        // Act
        await foreach (var _ in sentryChatClient.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "hi")]))
        {
        }

        // Assert
        var chatSpan = transaction.Spans.Single(s => s.Operation == SentryAIConstants.SpanAttributes.ChatOperation);
        chatSpan.Data.Should().NotContainKey(SentryAIConstants.SpanAttributes.RequestMessages);
        chatSpan.Data.Should().NotContainKey(SentryAIConstants.SpanAttributes.ResponseText);
    }

    private static async Task GetResponseAsync(IChatClient client, bool streaming, ChatOptions? options)
    {
        if (streaming)
        {
            await foreach (var _ in client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "hi")], options))
            {
            }
        }
        else
        {
            await client.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")], options);
        }
    }

    private static void DisableGenAI(DataCollectionOptions dataCollection)
    {
        dataCollection.GenAI.Inputs = false;
        dataCollection.GenAI.Outputs = false;
    }

    private static async IAsyncEnumerable<ChatResponseUpdate> CreateFailingStreamingUpdatesAsync(Exception exception)
    {
        yield return new ChatResponseUpdate(ChatRole.System, "Hello");
        await Task.Yield();
        throw exception;
    }

    private static async IAsyncEnumerable<ChatResponseUpdate> CreateStreamingUpdatesAsync(ChatResponse response)
    {
        await Task.Yield();
        foreach (var update in response.ToChatResponseUpdates())
        {
            yield return update;
        }
    }

    private static async IAsyncEnumerable<ChatResponseUpdate> CreateTestStreamingUpdatesAsync()
    {
        yield return new ChatResponseUpdate(ChatRole.System, "Hello");
        await Task.Yield();
        yield return new ChatResponseUpdate(ChatRole.System, " World!");
    }
}
