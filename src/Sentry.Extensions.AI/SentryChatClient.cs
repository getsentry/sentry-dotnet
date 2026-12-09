using Microsoft.Extensions.AI;
using Sentry.Internal;

namespace Sentry.Extensions.AI;

internal sealed class SentryChatClient : DelegatingChatClient
{
    private readonly ActivitySource _activitySource;
    private readonly IHub _hub;
    private readonly SentryAIOptions _sentryAIOptions;

    public SentryChatClient(IChatClient client, Action<SentryAIOptions>? configure = null) : this(null, null, client, configure)
    {
    }

    /// <summary>
    /// Internal overload for testing
    /// </summary>
    internal SentryChatClient(ActivitySource? activitySource, IHub? hub, IChatClient client, Action<SentryAIOptions>? configure = null) : base(client)
    {
        _activitySource = activitySource ?? SentryAIActivitySource.Instance;
        _hub = hub ?? HubAdapter.Instance;
        _sentryAIOptions = new SentryAIOptions();
        configure?.Invoke(_sentryAIOptions);
    }

    /// <inheritdoc cref="IChatClient"/>
    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        // Convert to array to avoid multiple enumeration
        var chatMessages = messages as ChatMessage[] ?? messages.ToArray();
        var agentSpan = TryGetAgentSpan(options, out var isFICCSpan);
        var chatSpan = CreateChatSpan(agentSpan, options);
        var sentryOptions = _hub.GetSentryOptions();

        try
        {
            SentryAISpanEnricher.EnrichWithRequest(chatSpan, chatMessages, options, _sentryAIOptions, sentryOptions,
                SentryAIConstants.SpanOperations.Chat);
            SentryAISpanEnricher.EnrichWithRequest(agentSpan, chatMessages, options, _sentryAIOptions, sentryOptions,
                SentryAIConstants.SpanOperations.InvokeAgent);

            var response = await base.GetResponseAsync(chatMessages, options, cancellationToken).ConfigureAwait(false);

            SentryAISpanEnricher.EnrichWithResponse(chatSpan, response, _sentryAIOptions, sentryOptions);
            SentryAISpanEnricher.EnrichWithResponse(agentSpan, response, _sentryAIOptions, sentryOptions);
            AfterResponseCleanup(chatSpan, agentSpan, isFICCSpan);

            return response;
        }
        catch (Exception ex)
        {
            AfterResponseCleanup(chatSpan, agentSpan, isFICCSpan, ex);
            throw;
        }
    }

    /// <inheritdoc cref="IChatClient"/>
    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        // Convert to array to avoid multiple enumeration
        var chatMessages = messages as ChatMessage[] ?? messages.ToArray();
        var agentSpan = TryGetAgentSpan(options, out var isFICCSpan);
        var chatSpan = CreateChatSpan(agentSpan, options);
        var sentryOptions = _hub.GetSentryOptions();

        var responses = new List<ChatResponseUpdate>();

        // Incorrect Roslyn analyzer error when doing await using on IAsyncDisposable
        // https://github.com/dotnet/roslyn-analyzers/issues/5712
#pragma warning disable CA2007
        await using var enumerator = base
            .GetStreamingResponseAsync(chatMessages, options, cancellationToken)
            .ConfigureAwait(false)
            .GetAsyncEnumerator();
#pragma warning restore CA2007
        SentryAISpanEnricher.EnrichWithRequest(chatSpan, chatMessages, options, _sentryAIOptions, sentryOptions,
            SentryAIConstants.SpanOperations.Chat);
        SentryAISpanEnricher.EnrichWithRequest(agentSpan, chatMessages, options, _sentryAIOptions, sentryOptions,
            SentryAIConstants.SpanOperations.InvokeAgent);

        while (true)
        {
            ChatResponseUpdate? current;
            try
            {
                var hasNext = await enumerator.MoveNextAsync();

                if (!hasNext)
                {
                    SentryAISpanEnricher.EnrichWithStreamingResponses(chatSpan, responses, _sentryAIOptions,
                        sentryOptions);
                    SentryAISpanEnricher.EnrichWithStreamingResponses(agentSpan, responses, _sentryAIOptions,
                        sentryOptions);
                    AfterResponseCleanup(chatSpan, agentSpan, isFICCSpan);

                    yield break;
                }

                current = enumerator.Current;
                responses.Add(current);
            }
            catch (Exception ex)
            {
                AfterResponseCleanup(chatSpan, agentSpan, isFICCSpan, ex);
                throw;
            }

            yield return current;
        }
    }

    /// <inheritdoc/>
    public override object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceType == typeof(ActivitySource) ? _activitySource : base.GetService(serviceType, serviceKey);

    private void AfterResponseCleanup(ISpan chatSpan, ISpan agentSpan, bool isFICCSpan, Exception? exception = null)
    {
        // If there was an exception, we finish all spans and return
        if (exception != null)
        {
            chatSpan.Finish(exception);
            agentSpan.Finish(exception);
            _hub.CaptureException(exception);
            return;
        }

        chatSpan.Finish(SpanStatus.Ok);

        // SentryAIActivityListener finishes the span of FunctionInvokingChatClient (FICC) when its activity stops
        if (!isFICCSpan)
        {
            agentSpan.Finish();
        }
    }

    private ISpan TryGetAgentSpan(ChatOptions? options, out bool isFICCSpan)
    {
        // If FunctionInvokingChatClient(FICC) wraps SentryChatClient, we should be able to get the agent span from the current activity
        // The activity we attached the span to may be an ancestor of the current activity, we must search the parents for the span
        var ficcActivity = SentryAIUtil.GetFICCActivity();

        // A tool can call another client without tools, which is a separate agent run
        if (options?.Tools == null && ficcActivity?.GetAIOptions() is { } ficcOptions && ficcOptions != _sentryAIOptions)
        {
            ficcActivity = null;
        }

        // FICC invokes tools in this activity, so SentryInstrumentedFunction reads its recording options from here
        ficcActivity?.SetAIOptions(_sentryAIOptions);

        var ficcSpan = ficcActivity?.GetFICCSpan();
        isFICCSpan = ficcSpan is not null;

        // If we couldn't find the Activity, then FICC is not wrapping SentryChatClient. Return a new span from the hub
        return ficcSpan ?? _hub.StartSpan(SentryAIConstants.SpanAttributes.InvokeAgentOperation,
            SentryAIConstants.SpanAttributes.InvokeAgentDescription);
    }

    private ISpan CreateChatSpan(ISpan? agentSpan, ChatOptions? options)
    {
        var chatSpanName = options is null || string.IsNullOrEmpty(options.ModelId)
            ? "chat unknown model"
            : $"chat {options.ModelId}";
        return agentSpan is not null
            ? agentSpan.StartChild(SentryAIConstants.SpanAttributes.ChatOperation, chatSpanName)
            : _hub.StartSpan(SentryAIConstants.SpanAttributes.ChatOperation, chatSpanName);
    }
}
