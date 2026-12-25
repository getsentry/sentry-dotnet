namespace Sentry.AspNetCore.Tunnel;

/// <summary>
/// A DSN read and written the way the JavaScript SDK does, so that its tunnel path matches the one the browser derives.
/// Not <see cref="Dsn"/> or <see cref="Uri"/>: they lowercase the host and drop a default port, which changes the path.
/// </summary>
internal sealed partial class TunnelDsn
{
    // dsnFromString in sentry-javascript's packages/core/src/utils/dsn.ts, with JavaScript's ASCII \w, \d and .
    private const string DsnPattern =
        @"^(?:([A-Za-z0-9_]+):)//(?:([A-Za-z0-9_]+)(?::([A-Za-z0-9_]+)?)?@)((?:\[[:.%A-Za-z0-9_]+\]|[A-Za-z0-9_.-]+))(?::([0-9]+))?/([^\n\r\u2028\u2029]+)";

#if NET9_0_OR_GREATER
    [GeneratedRegex(DsnPattern, RegexOptions.CultureInvariant)]
    private static partial Regex DsnRegex { get; }
#else
    [GeneratedRegex(DsnPattern, RegexOptions.CultureInvariant)]
    private static partial Regex CreateDsnRegex();
    private static readonly Regex DsnRegex = CreateDsnRegex();
#endif

    private const string Base36Digits = "0123456789abcdefghijklmnopqrstuvwxyz";

    private readonly string _publicKey;
    private readonly string _projectId;

    private TunnelDsn(string normalized, string tunnelPath, Uri envelopeEndpoint, string host, string publicKey, string projectId)
    {
        Normalized = normalized;
        TunnelPath = tunnelPath;
        EnvelopeEndpoint = envelopeEndpoint;
        Host = host;
        _publicKey = publicKey;
        _projectId = projectId;
    }

    /// <summary>
    /// <c>protocol://publicKey@host[:port]/[path/]projectId</c>, as <c>dsnToString</c> writes it.
    /// </summary>
    public string Normalized { get; }

    public string TunnelPath { get; }

    public Uri EnvelopeEndpoint { get; }

    public string Host { get; }

    public static TunnelDsn? TryParse(string? dsn)
    {
        if (dsn is null || DsnRegex.Match(dsn) is not { Success: true } match)
        {
            return null;
        }

        var protocol = match.Groups[1].Value;
        var publicKey = match.Groups[2].Value;
        var host = match.Groups[4].Value;
        var port = match.Groups[5].Value;
        var path = string.Empty;
        var projectId = match.Groups[6].Value;

        var lastSlash = projectId.LastIndexOf('/');
        if (lastSlash >= 0)
        {
            path = projectId[..lastSlash];
            projectId = projectId[(lastSlash + 1)..];
        }

        var projectIdDigits = 0;
        while (projectIdDigits < projectId.Length && char.IsAsciiDigit(projectId[projectIdDigits]))
        {
            projectIdDigits++;
        }

        if (protocol is not ("http" or "https") || projectIdDigits == 0)
        {
            return null;
        }

        return Create(protocol, publicKey, host, port, path, projectId[..projectIdDigits]);
    }

    public TunnelDsn? ToHttpsWithoutPortOrPath() =>
        Create("https", _publicKey, Host, port: string.Empty, path: string.Empty, _projectId);

    private static TunnelDsn? Create(string protocol, string publicKey, string host, string port, string path, string projectId)
    {
        var hostAndPort = port.Length > 0 ? $"{host}:{port}" : host;
        var pathPrefix = path.Length > 0 ? $"{path}/" : string.Empty;

        var normalized = $"{protocol}://{publicKey}@{hostAndPort}/{pathPrefix}{projectId}";
        if (!Uri.TryCreate(
                $"{protocol}://{hostAndPort}/{pathPrefix}api/{projectId}/envelope/?sentry_version=7&sentry_key={publicKey}",
                UriKind.Absolute,
                out var envelopeEndpoint))
        {
            return null;
        }

        return new TunnelDsn(normalized, $"/{ToBase36(Fnv1a32(normalized))}", envelopeEndpoint, host, publicKey, projectId);
    }

    // fnv1a32 in sentry-javascript's packages/core/src/utils/hash.ts, over the DSN's UTF-8 bytes.
    internal static uint Fnv1a32(string input)
    {
        var hash = 0x811c9dc5u;
        foreach (var b in Encoding.UTF8.GetBytes(input))
        {
            hash ^= b;
            hash = unchecked(hash * 0x01000193u);
        }

        return hash;
    }

    internal static string ToBase36(uint value)
    {
        Span<char> digits = stackalloc char[7];
        var start = digits.Length;
        do
        {
            digits[--start] = Base36Digits[(int)(value % 36)];
            value /= 36;
        } while (value > 0);

        return new string(digits[start..]);
    }
}
