using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Sentry.AspNetCore.Tunnel;

namespace Sentry.AspNetCore.Tests.Tunnel;

public class ManagedTunnelTests : IDisposable
{
    private const string ServerDsn = "https://server@o1.ingest.sentry.io/1";
    private const string BrowserDsn = "https://browser@o1.ingest.sentry.io/2";
    private const string OtherDsn = "https://other@o1.ingest.sentry.io/3";

    // Computed by sentry-javascript's getTunnelPath.
    private const string ServerTunnelPath = "/1e0ylhy";
    private const string BrowserTunnelPath = "/1wwzlnw";

    private const int AppStatusCode = StatusCodes.Status418ImATeapot;

    private readonly SentryStub _sentry = new();
    private readonly RecordingTransport _transport = new();
    private TestServer _server;

    private static string Envelope(string dsn) =>
        $$"""
          {"dsn":"{{dsn}}","sent_at":"2026-01-01T00:00:00.000Z"}
          {"type":"session"}
          {"sid":"fda00e933162466c849962eaea0cfaff"}
          """;

    private TestServer CreateServer(Action<SentryAspNetCoreOptions> configureOptions = null)
    {
        _server = new TestServer(new WebHostBuilder()
            .UseSentry(o =>
            {
                o.Dsn = ServerDsn;
                o.Transport = _transport;
                o.CreateHttpMessageHandler = () => _sentry;
                o.TracesSampleRate = 1;
                o.Tunnel.Enabled = true;
                o.Tunnel.AllowedDsns.Add(BrowserDsn);
                o.DisableAppDomainProcessExitFlush();
                configureOptions?.Invoke(o);
            })
            .ConfigureServices(services => services.AddRouting())
            .Configure(app =>
            {
                app.UseRouting();
                app.UseEndpoints(endpoints => endpoints.Map("/{**path}", context =>
                {
                    context.Response.StatusCode = AppStatusCode;
                    return Task.CompletedTask;
                }));
            }));
        return _server;
    }

    private static HttpRequestMessage Post(string path, string body) =>
        new(HttpMethod.Post, path) { Content = new StringContent(body) };

    [Theory]
    [InlineData(BrowserTunnelPath, BrowserDsn, "https://o1.ingest.sentry.io/api/2/envelope/?sentry_version=7&sentry_key=browser")]
    [InlineData(BrowserTunnelPath + "/", BrowserDsn, "https://o1.ingest.sentry.io/api/2/envelope/?sentry_version=7&sentry_key=browser")]
    [InlineData(BrowserTunnelPath, "https://browser:secret@o1.ingest.sentry.io/2", "https://o1.ingest.sentry.io/api/2/envelope/?sentry_version=7&sentry_key=browser")]
    [InlineData(ServerTunnelPath, ServerDsn, "https://o1.ingest.sentry.io/api/1/envelope/?sentry_version=7&sentry_key=server")]
    public async Task Post_AllowedDsn_ForwardsEnvelopeToSentry(string path, string envelopeDsn, string expectedUrl)
    {
        var client = CreateServer().CreateClient();
        var envelope = Envelope(envelopeDsn);

        var response = await client.SendAsync(Post(path, envelope));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Be(SentryStub.ResponseBody);
        var forwarded = _sentry.Requests.Should().ContainSingle().Subject;
        forwarded.Url.Should().Be(expectedUrl);
        forwarded.Body.Should().Be(envelope);
        forwarded.ContentType.Should().Be("application/x-sentry-envelope");
    }

    [Fact]
    public async Task Post_DsnNotAllowed_Returns403()
    {
        var client = CreateServer().CreateClient();

        var response = await client.SendAsync(Post(BrowserTunnelPath, Envelope(OtherDsn)));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        _sentry.Requests.Should().BeEmpty();
    }

    [Theory]
    [InlineData("not json\n{}")]
    [InlineData("null\n{}")]
    [InlineData("{}\n{}")]
    [InlineData("""{"dsn":1}""")]
    public async Task Post_InvalidEnvelopeHeader_Returns400(string body)
    {
        var client = CreateServer().CreateClient();

        var response = await client.SendAsync(Post(BrowserTunnelPath, body));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        _sentry.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task Post_EnvelopeHeaderOver64KB_Returns400()
    {
        var client = CreateServer().CreateClient();
        var header = $$"""{"dsn":"{{BrowserDsn}}","padding":"{{new string('x', 64 * 1024)}}"}""";

        var response = await client.SendAsync(Post(BrowserTunnelPath, $"{header}\n{{}}"));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        _sentry.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task Post_EmptyBody_Returns411()
    {
        var client = CreateServer().CreateClient();

        var response = await client.SendAsync(Post(BrowserTunnelPath, ""));

        response.StatusCode.Should().Be(HttpStatusCode.LengthRequired);
    }

    [Fact]
    public async Task Post_SentryAnswers_PassesStatusAndRateLimitHeadersBack()
    {
        _sentry.Response = () =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            {
                Content = new StringContent("", Encoding.UTF8, "text/plain"),
            };
            response.Headers.Add("Retry-After", "60");
            response.Headers.Add("X-Sentry-Rate-Limits", "60:error:key");
            response.Headers.Add("X-Other", "dropped");
            return response;
        };
        var client = CreateServer().CreateClient();

        var response = await client.SendAsync(Post(BrowserTunnelPath, Envelope(BrowserDsn)));

        response.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        response.Headers.GetValues("Retry-After").Should().Equal("60");
        response.Headers.GetValues("X-Sentry-Rate-Limits").Should().Equal("60:error:key");
        response.Headers.Contains("X-Other").Should().BeFalse();
        response.Content.Headers.ContentType!.MediaType.Should().Be("text/plain");
    }

    [Fact]
    public async Task Post_SentryUnreachable_Returns502()
    {
        _sentry.Response = () => throw new HttpRequestException("unreachable");
        var client = CreateServer().CreateClient();

        var response = await client.SendAsync(Post(BrowserTunnelPath, Envelope(BrowserDsn)));

        response.StatusCode.Should().Be(HttpStatusCode.BadGateway);
    }

    [Fact]
    public async Task Post_ClientHeaders_ArePassedOn()
    {
        var server = CreateServer();
        var envelope = Encoding.UTF8.GetBytes(Envelope(BrowserDsn));

        await server.SendAsync(context =>
        {
            context.Request.Method = HttpMethods.Post;
            context.Request.Path = BrowserTunnelPath;
            context.Request.Body = new MemoryStream(envelope);
            context.Request.ContentLength = envelope.Length;
            context.Request.Headers.UserAgent = "Browser/1.0";
            context.Request.Headers.Origin = "https://app.example.com";
            context.Request.Headers.Referer = "https://app.example.com/page";
            context.Request.Headers["Sec-CH-UA-Platform"] = "\"macOS\"";
            context.Request.Headers.Cookie = "session=secret";
            context.Request.Headers["X-Forwarded-For"] = "203.0.113.7";
            context.Connection.RemoteIpAddress = IPAddress.Parse("10.0.0.1");
        });

        var headers = _sentry.Requests.Should().ContainSingle().Subject.Headers;
        using (new AssertionScope())
        {
            headers["User-Agent"].Should().Be("Browser/1.0");
            headers["Origin"].Should().Be("https://app.example.com");
            headers["Referer"].Should().Be("https://app.example.com/page");
            headers["Sec-CH-UA-Platform"].Should().Be("\"macOS\"");
            headers["X-Forwarded-For"].Should().Be("203.0.113.7, 10.0.0.1");
            headers["X-Sentry-Forwarded-For"].Should().Be("203.0.113.7");
            headers.Should().NotContainKey("Cookie");
        }
    }

    [Fact]
    public async Task Post_NoForwardedForHeader_SendsRemoteIp()
    {
        var server = CreateServer();
        var envelope = Encoding.UTF8.GetBytes(Envelope(BrowserDsn));

        await server.SendAsync(context =>
        {
            context.Request.Method = HttpMethods.Post;
            context.Request.Path = BrowserTunnelPath;
            context.Request.Body = new MemoryStream(envelope);
            context.Request.ContentLength = envelope.Length;
            context.Connection.RemoteIpAddress = IPAddress.Parse("10.0.0.1");
        });

        var headers = _sentry.Requests.Should().ContainSingle().Subject.Headers;
        headers["X-Forwarded-For"].Should().Be("10.0.0.1");
        headers["X-Sentry-Forwarded-For"].Should().Be("10.0.0.1");
    }

    [Theory]
    [InlineData("GET", BrowserTunnelPath)]
    [InlineData("POST", "/other")]
    [InlineData("POST", BrowserTunnelPath + "/more")]
    public async Task NotATunnelRequest_ReachesApp(string method, string path)
    {
        var client = CreateServer().CreateClient();
        var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method == "POST")
        {
            request.Content = new StringContent(Envelope(BrowserDsn));
        }

        var response = await client.SendAsync(request);

        ((int)response.StatusCode).Should().Be(AppStatusCode);
        _sentry.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task TunnelDisabled_ReachesApp()
    {
        var client = CreateServer(o => o.Tunnel.Enabled = false).CreateClient();

        var response = await client.SendAsync(Post(BrowserTunnelPath, Envelope(BrowserDsn)));

        ((int)response.StatusCode).Should().Be(AppStatusCode);
        _sentry.Requests.Should().BeEmpty();
    }

    [Theory]
    [InlineData("/app")]
    [InlineData("app/")]
    [InlineData("./app")]
    public async Task BasePath_IsStrippedBeforeMatching(string basePath)
    {
        var client = CreateServer(o => o.Tunnel.BasePath = basePath).CreateClient();

        var underBasePath = await client.SendAsync(Post("/app" + BrowserTunnelPath, Envelope(BrowserDsn)));
        var withoutBasePath = await client.SendAsync(Post(BrowserTunnelPath, Envelope(BrowserDsn)));

        underBasePath.StatusCode.Should().Be(HttpStatusCode.OK);
        ((int)withoutBasePath.StatusCode).Should().Be(AppStatusCode);
    }

    [Fact]
    public async Task Post_TunnelRequest_RecordsNoTransaction()
    {
        var server = CreateServer();
        var client = server.CreateClient();

        await client.SendAsync(Post(BrowserTunnelPath, Envelope(BrowserDsn)));
        await client.SendAsync(Post("/other", Envelope(BrowserDsn)));
        server.Dispose();

        _transport.Payloads.OfType<JsonSerializable>().Select(p => p.Source).OfType<SentryTransaction>()
            .Should().ContainSingle().Which.Request.Url.Should().EndWith("/other");
    }

    [Fact]
    public async Task InvokeAsync_TunnelRequest_DropsTheRequestActivity()
    {
        var options = new SentryAspNetCoreOptions { Dsn = ServerDsn, CreateHttpMessageHandler = () => _sentry };
        using var tunnel = ManagedTunnel.Create(options)!;
        var envelope = Encoding.UTF8.GetBytes(Envelope(ServerDsn));
        var context = new DefaultHttpContext
        {
            Request =
            {
                Method = HttpMethods.Post,
                Path = ServerTunnelPath,
                Body = new MemoryStream(envelope),
                ContentLength = envelope.Length,
            },
        };
        using var activity = new Activity("Microsoft.AspNetCore.Hosting.HttpRequestIn").Start();
        activity.ActivityTraceFlags = ActivityTraceFlags.Recorded;
        activity.IsAllDataRequested = true;

        await tunnel.InvokeAsync(context, _ => throw new InvalidOperationException("not a tunnel request"));

        activity.Recorded.Should().BeFalse();
        activity.IsAllDataRequested.Should().BeFalse();
    }

    [Fact]
    public void Create_InvalidAllowedDsn_IsSkipped()
    {
        var options = new SentryAspNetCoreOptions { Dsn = ServerDsn, Tunnel = { AllowedDsns = ["not a dsn", BrowserDsn] } };

        using var tunnel = ManagedTunnel.Create(options)!;

        tunnel.Paths.Should().BeEquivalentTo(ServerTunnelPath, BrowserTunnelPath);
    }

    [Fact]
    public void Create_NoDsn_ReturnsNull()
    {
        var options = new SentryAspNetCoreOptions { Dsn = SentryConstants.DisableSdkDsnValue };

        ManagedTunnel.Create(options).Should().BeNull();
    }

    public void Dispose() => _server?.Dispose();

    private sealed class SentryStub : HttpMessageHandler
    {
        public const string ResponseBody = """{"id":"fda00e933162466c849962eaea0cfaff"}""";

        public record ForwardedRequest(string Url, string Body, string ContentType, Dictionary<string, string> Headers);

        public List<ForwardedRequest> Requests { get; } = new();

        public Func<HttpResponseMessage> Response { get; set; } = () => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(ResponseBody, Encoding.UTF8, "application/json"),
        };

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requests.Add(new ForwardedRequest(
                request.RequestUri!.AbsoluteUri,
                await request.Content!.ReadAsStringAsync(cancellationToken),
                request.Content.Headers.ContentType?.MediaType,
                request.Headers.ToDictionary(h => h.Key, h => string.Join(", ", h.Value), StringComparer.OrdinalIgnoreCase)));
            return Response();
        }
    }
}
