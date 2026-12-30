using Sentry.Extensibility;

namespace Sentry.Internal;

internal class PollingNetworkStatusListener : INetworkStatusListener
{
    private readonly Func<IPing> _pingFactory;
    private IPing? _ping;
    private readonly int _initialDelayInMilliseconds;
    internal int _delayInMilliseconds;
    private readonly int _maxDelayInMilliseconds;
    private readonly Func<int, int> _backoffFunction;

    public PollingNetworkStatusListener(SentryOptions options, int initialDelayInMilliseconds = 500,
        int maxDelayInMilliseconds = 32_000, Func<int, int>? backoffFunction = null)
        : this(() => CreatePing(options), initialDelayInMilliseconds, maxDelayInMilliseconds, backoffFunction)
    {
    }

    internal PollingNetworkStatusListener(Func<IPing> pingFactory, int initialDelayInMilliseconds = 500,
        int maxDelayInMilliseconds = 32_000, Func<int, int>? backoffFunction = null)
    {
        _pingFactory = pingFactory;
        _initialDelayInMilliseconds = initialDelayInMilliseconds;
        _delayInMilliseconds = initialDelayInMilliseconds;
        _maxDelayInMilliseconds = maxDelayInMilliseconds;
        _backoffFunction = backoffFunction ?? (x => x * 2);
    }

    private static TcpPing CreatePing(SentryOptions options)
    {
        var uri = new Uri(options.Dsn!);
        return new TcpPing(uri.DnsSafeHost, uri.Port);
    }

    private volatile bool _online = true;
    public bool Online
    {
        get => _online;
        set => _online = value;
    }

    public async Task WaitForNetworkOnlineAsync(CancellationToken cancellationToken = default)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(_delayInMilliseconds, cancellationToken).ConfigureAwait(false);
                var checkResult = await (_ping ??= _pingFactory()).IsAvailableAsync(cancellationToken).ConfigureAwait(false);
                if (checkResult)
                {
                    _delayInMilliseconds = _initialDelayInMilliseconds;
                    Online = true;
                    return;
                }
                if (_delayInMilliseconds < _maxDelayInMilliseconds)
                {
                    _delayInMilliseconds = _backoffFunction(_delayInMilliseconds);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}
