using Sentry.AspNetCore.Tunnel;

namespace Sentry.AspNetCore.Tests.Tunnel;

public class TunnelDsnTests
{
    // Expected paths are computed by sentry-javascript's getTunnelPath.
    [Theory]
    [InlineData("https://public@dsn.ingest.sentry.io/1337", "/fdv680")]
    [InlineData("https://public:secret@dsn.ingest.sentry.io/1337", "/fdv680")]
    [InlineData("https://public@dsn.ingest.sentry.io/1337?x=1", "/fdv680")]
    [InlineData("https://public@dsn.ingest.sentry.io/1337abc", "/fdv680")]
    [InlineData("https://public@dsn.ingest.sentry.io//1337", "/fdv680")]
    [InlineData("https://public@dsn.ingest.sentry.io/a//1337", "/qvett1")]
    [InlineData("https://public@o1.ingest.sentry.io/1337", "/16bejtj")]
    [InlineData("https://public@dsn.ingest.sentry.io:443/1337", "/1fbdot5")]
    [InlineData("http://public@localhost:9000/sentry/1337", "/1bpx1j3")]
    [InlineData("https://public@Sentry.Example.com/a/b/42", "/1qhclt7")]
    [InlineData("https://public@[::1]:8000/7", "/ycwyck")]
    [InlineData("http://key@localhost:9000/sub/path/42", "/11v3nru")]
    [InlineData("https://public@dsn.ingest.sentry.io/pfäd/1337", "/1fj150w")]
    public void TryParse_ValidDsn_TunnelPathMatchesJavaScriptSdk(string dsn, string expectedPath)
    {
        var parsed = TunnelDsn.TryParse(dsn);

        parsed!.TunnelPath.Should().Be(expectedPath);
    }

    [Theory]
    [InlineData("https://public:secret@dsn.ingest.sentry.io/1337", "https://public@dsn.ingest.sentry.io/1337")]
    [InlineData("https://public@dsn.ingest.sentry.io/1337abc", "https://public@dsn.ingest.sentry.io/1337")]
    [InlineData("https://public@Sentry.Example.com:0443/a/b/42", "https://public@Sentry.Example.com:0443/a/b/42")]
    public void TryParse_ValidDsn_NormalizesLikeJavaScriptSdk(string dsn, string expected)
    {
        var parsed = TunnelDsn.TryParse(dsn);

        parsed!.Normalized.Should().Be(expected);
    }

    [Theory]
    [InlineData("https://public@o1.ingest.sentry.io/1337",
        "https://o1.ingest.sentry.io/api/1337/envelope/?sentry_version=7&sentry_key=public")]
    [InlineData("http://public@sentry.example.com:9000/prefix/path/42",
        "http://sentry.example.com:9000/prefix/path/api/42/envelope/?sentry_version=7&sentry_key=public")]
    public void TryParse_ValidDsn_EnvelopeEndpointKeepsSchemePortAndPath(string dsn, string expected)
    {
        var parsed = TunnelDsn.TryParse(dsn);

        parsed!.EnvelopeEndpoint.AbsoluteUri.Should().Be(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not a dsn")]
    [InlineData("ftp://public@dsn.ingest.sentry.io/1337")]
    [InlineData("https://dsn.ingest.sentry.io/1337")]
    [InlineData("https://public@dsn.ingest.sentry.io/1337/")]
    [InlineData("https://public@dsn.ingest.sentry.io/project")]
    [InlineData("https://public@dsn.ingest.sentry.io:99999/1337")]
    public void TryParse_InvalidDsn_ReturnsNull(string dsn)
    {
        TunnelDsn.TryParse(dsn).Should().BeNull();
    }

    [Theory]
    [InlineData(0u, "0")]
    [InlineData(35u, "z")]
    [InlineData(36u, "10")]
    [InlineData(uint.MaxValue, "1z141z3")]
    public void ToBase36_MatchesJavaScriptToString(uint value, string expected)
    {
        TunnelDsn.ToBase36(value).Should().Be(expected);
    }
}
