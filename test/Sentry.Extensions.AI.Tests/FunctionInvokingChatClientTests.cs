using Microsoft.Extensions.AI;

namespace Sentry.Extensions.AI.Tests;

public class FunctionInvokingChatClientTests : IDisposable
{
    private readonly Hub _hub = new(new SentryOptions { Dsn = ValidDsn, TracesSampleRate = 1.0 });
    private readonly ActivityListener _listener;
    private readonly ITransactionTracer _transaction;

    public FunctionInvokingChatClientTests()
    {
        _listener = SentryAIActivityListener.CreateListener(_hub);
        _transaction = _hub.StartTransaction("test-function-invocation", "test");
        _hub.ConfigureScope(scope => scope.Transaction = _transaction);
    }

    public void Dispose()
    {
        _listener.Dispose();
        _hub.Dispose();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetResponse_WithoutTools_RecordsOneFinishedAgentSpan(bool streaming)
    {
        // Arrange
        var client = CreateClient(new ScriptedChatClient(TextResponse(inputTokens: 100)));

        // Act
        await GetResponseAsync(client, streaming, options: null);

        // Assert
        AssertOneFinishedAgentRun(chatCalls: 1, inputTokens: 100);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetResponse_ToolLoop_RecordsOneFinishedAgentSpan(bool streaming)
    {
        // Arrange
        var client = CreateClient(new ScriptedChatClient(ToolCallResponse(inputTokens: 100), TextResponse(inputTokens: 200)));
        var options = new ChatOptions { Tools = [AIFunctionFactory.Create(() => "Sunny", "GetWeather")] };

        // Act
        await GetResponseAsync(client, streaming, options);

        // Assert
        AssertOneFinishedAgentRun(chatCalls: 2, inputTokens: 300);
    }

    private IChatClient CreateClient(IChatClient innerClient) =>
        new FunctionInvokingChatClient(new SentryChatClient(SentryAIActivitySource.CreateSource(), _hub, innerClient));

    private static async Task GetResponseAsync(IChatClient client, bool streaming, ChatOptions? options)
    {
        if (streaming)
        {
            await foreach (var _ in client.GetStreamingResponseAsync("hi", options))
            {
            }
        }
        else
        {
            await client.GetResponseAsync("hi", options);
        }
    }

    private void AssertOneFinishedAgentRun(int chatCalls, long inputTokens)
    {
        var agentSpan = _transaction.Spans.Should()
            .ContainSingle(s => s.Operation == SentryAIConstants.SpanAttributes.InvokeAgentOperation).Subject;
        agentSpan.IsFinished.Should().BeTrue();
        agentSpan.Data[SentryAIConstants.SpanAttributes.UsageInputTokens].Should().Be(inputTokens);
        _transaction.Spans.Where(s => s.Operation == SentryAIConstants.SpanAttributes.ChatOperation).Should()
            .HaveCount(chatCalls)
            .And.AllSatisfy(s => s.ParentSpanId.Should().Be(agentSpan.SpanId));
    }

    private static ChatResponse TextResponse(long inputTokens) =>
        Response(new TextContent("Sunny in Paris"), inputTokens);

    private static ChatResponse ToolCallResponse(long inputTokens) =>
        Response(new FunctionCallContent("call-1", "GetWeather"), inputTokens);

    private static ChatResponse Response(AIContent content, long inputTokens) =>
        new(new ChatMessage(ChatRole.Assistant, [content]))
        {
            Usage = new UsageDetails { InputTokenCount = inputTokens, OutputTokenCount = 10 }
        };

    private sealed class ScriptedChatClient(params ChatResponse[] responses) : IChatClient
    {
        private int _calls;

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(responses[_calls++]);

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var response = await GetResponseAsync(messages, options, cancellationToken);
            foreach (var update in response.ToChatResponseUpdates())
            {
                yield return update;
            }
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
