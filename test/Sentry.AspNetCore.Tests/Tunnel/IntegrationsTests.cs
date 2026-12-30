using System.IO.Pipelines;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Sentry.AspNetCore;
using Sentry.AspNetCore.TestUtils;

namespace Sentry.Tunnel.Tests;

public class IntegrationsTests : IDisposable
{
    private readonly IHost _host;
    private HttpClient _httpClient;
    private MockHttpMessageHandler _httpMessageHandler;
    private readonly InMemoryDiagnosticLogger _logger = new();
    private const string FakeRequestIp = "192.168.200.200";

    public IntegrationsTests()
    {
        _host = TestServerHost.Start(builder => builder
            .ConfigureServices(s =>
            {
                s.AddSentryTunneling("sentry.mywebsite.com");
                s.Configure<SentryAspNetCoreOptions>(o =>
                {
                    o.Debug = true;
                    o.DiagnosticLogger = _logger;
                });
                _httpMessageHandler = new MockHttpMessageHandler("{}", HttpStatusCode.OK);
                _httpClient = new HttpClient(_httpMessageHandler);
                var factory = Substitute.For<IHttpClientFactory>();
                factory.CreateClient("SentryTunnel").Returns(_httpClient);
                s.AddSingleton(factory);
            })
            .Configure(app =>
            {
                app.Use((context, next) =>
                {
                    // The context doesn't get sent by TestServer automatically... so we fake a remote request here
                    context.Connection.RemoteIpAddress = IPAddress.Parse(FakeRequestIp);
                    return next();
                });
                app.UseSentryTunneling();
            }));
    }

    [Theory]
    [InlineData("sentry.io")]
    [InlineData("ingest.sentry.io")]
    [InlineData("o12345.ingest.sentry.io")]
    public async Task TunnelMiddleware_CanForwardValidEnvelope(string host)
    {
        var requestMessage = new HttpRequestMessage(new HttpMethod("POST"), "/tunnel")
        {
            Content = new StringContent(
                $$"""
                  {"sent_at":"2021-01-01T00:00:00.000Z","sdk":{"name":"sentry.javascript.browser","version":"6.8.0"},"dsn":"https://dns@{{host}}/1"}
                  {"type":"session"}
                  {"sid":"fda00e933162466c849962eaea0cfaff"}
                  """)
        };
        await _host.GetTestClient().SendAsync(requestMessage);

        Assert.Equal(1, _httpMessageHandler.NumberOfCalls);
    }

    [Fact]
    public async Task TunnelMiddleware_DoesNotForwardEnvelopeWithoutDsn()
    {
        var requestMessage = new HttpRequestMessage(new HttpMethod("POST"), "/tunnel")
        {
            Content = new StringContent(
                """
                {}
                {"type":"session"}
                {"sid":"fda00e933162466c849962eaea0cfaff"}
                """)
        };
        var response = await _host.GetTestClient().SendAsync(requestMessage);

        Assert.Equal(0, _httpMessageHandler.NumberOfCalls);
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task TunnelMiddleware_DoesNotForwardEnvelopeToArbitraryHost()
    {
        var requestMessage = new HttpRequestMessage(new HttpMethod("POST"), "/tunnel");
        requestMessage.Content = new StringContent(
            """
            {"sent_at":"2021-01-01T00:00:00.000Z","sdk":{"name":"sentry.javascript.browser","version":"6.8.0"},"dsn":"https://dns@evil.com/1"}
            {"type":"session"}
            {"sid":"fda00e933162466c849962eaea0cfaff"}
            """);
        var response = await _host.GetTestClient().SendAsync(requestMessage);

        Assert.Equal(0, _httpMessageHandler.NumberOfCalls);
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task TunnelMiddleware_CanForwardEnvelopeToWhiteListedHost()
    {
        var requestMessage = new HttpRequestMessage(new HttpMethod("POST"), "/tunnel")
        {
            Content = new StringContent(
                """
                {"sent_at":"2021-01-01T00:00:00.000Z","sdk":{"name":"sentry.javascript.browser","version":"6.8.0"},"dsn":"https://dns@sentry.mywebsite.com/1"}
                {"type":"session"}
                {"sid":"fda00e933162466c849962eaea0cfaff"}
                """)
        };
        await _host.GetTestClient().SendAsync(requestMessage);

        Assert.Equal(1, _httpMessageHandler.NumberOfCalls);
        _httpMessageHandler.LastRequest.RequestUri!.AbsoluteUri.Should()
            .Be("https://sentry.mywebsite.com/api/1/envelope/?sentry_version=7&sentry_key=dns");
    }

    [Fact]
    public async Task TunnelMiddleware_ListedHost_ForwardsOverHttpsWithoutPortOrPath()
    {
        var requestMessage = new HttpRequestMessage(new HttpMethod("POST"), "/tunnel")
        {
            Content = new StringContent(
                """
                {"dsn":"http://dns@sentry.mywebsite.com:9000/secret/admin#/1"}
                {"type":"session"}
                {"sid":"fda00e933162466c849962eaea0cfaff"}
                """)
        };
        await _host.GetTestClient().SendAsync(requestMessage);

        _httpMessageHandler.LastRequest.RequestUri!.AbsoluteUri.Should()
            .Be("https://sentry.mywebsite.com/api/1/envelope/?sentry_version=7&sentry_key=dns");
    }

    [Theory]
    [InlineData("http://dns@o1.ingest.sentry.io/1")]
    [InlineData("https://dns@o1.ingest.sentry.io:8443/1")]
    [InlineData("https://dns@o1.ingest.sentry.io/prefix/1")]
    public async Task TunnelMiddleware_SentryHostNotListed_ForwardsOverHttpsWithoutPortOrPath(string dsn)
    {
        var requestMessage = new HttpRequestMessage(new HttpMethod("POST"), "/tunnel")
        {
            Content = new StringContent(
                $$"""
                  {"dsn":"{{dsn}}"}
                  {"type":"session"}
                  {"sid":"fda00e933162466c849962eaea0cfaff"}
                  """)
        };
        await _host.GetTestClient().SendAsync(requestMessage);

        _httpMessageHandler.LastRequest.RequestUri!.AbsoluteUri.Should()
            .Be("https://o1.ingest.sentry.io/api/1/envelope/?sentry_version=7&sentry_key=dns");
    }

    [Fact]
    public async Task TunnelMiddleware_XForwardedFor_RetainsOriginIp()
    {
        // Arrange: Create a request with X-Forwarded-For header
        var requestMessage = new HttpRequestMessage(new HttpMethod("POST"), "/tunnel")
        {
            Content = new StringContent(
                """
                {"sent_at":"2021-01-01T00:00:00.000Z","sdk":{"name":"sentry.javascript.browser","version":"6.8.0"},"dsn":"https://dns@sentry.io/1"}
                {"type":"session"}
                {"sid":"fda00e933162466c849962eaea0cfaff"}
                """)
        };
        const string originalForwardedFor = "192.168.1.100, 10.0.0.1";
        requestMessage.Headers.Add("X-Forwarded-For", originalForwardedFor);

        // Act
        await _host.GetTestClient().SendAsync(requestMessage);

        // Assert
        Assert.Equal(1, _httpMessageHandler.NumberOfCalls);

        var forwardedRequest = _httpMessageHandler.LastRequest;
        Assert.NotNull(forwardedRequest);

        Assert.True(forwardedRequest.Headers.Contains("X-Forwarded-For"));
        var forwardedForHeader = forwardedRequest.Headers.GetValues("X-Forwarded-For").FirstOrDefault();
        Assert.NotNull(forwardedForHeader);
        forwardedForHeader.Should().Be($"{originalForwardedFor}, {FakeRequestIp}");
    }

    [Fact]
    public async Task TunnelMiddleware_SlowUpload_FinishesBeforeForwardStarts()
    {
        var sentry = UseHandlerThatSendsTwice();
        var upload = new Pipe();
        await upload.Writer.WriteAsync(Envelope.AsMemory(0, 100));

        var response = SendAsync(upload.Reader.AsStream());
        await Task.WhenAny(sentry.Called.Task, Task.Delay(200));
        var forwardedEarly = sentry.Called.Task.IsCompleted;
        await upload.Writer.WriteAsync(Envelope.AsMemory(100));
        await upload.Writer.CompleteAsync();
        await response;

        forwardedEarly.Should().BeFalse("the client's timeout would count the browser's upload");
    }

    [Fact]
    public async Task TunnelMiddleware_HandlerSendsTwice_ForwardsWholeEnvelopeBothTimes()
    {
        var sentry = UseHandlerThatSendsTwice();

        var response = await SendAsync(new MemoryStream(Envelope));

        response.StatusCode.Should().Be(StatusCodes.Status200OK);
        sentry.Received.Should().HaveCount(2).And.AllBeEquivalentTo(Envelope);
    }

    [Fact]
    public async Task TunnelMiddleware_SentryUnreachable_Returns502AndLogsException()
    {
        var exception = new HttpRequestException("unreachable");
        _httpClient = new HttpClient(new UnreachableHandler(exception));
        _host.Services.GetRequiredService<IHttpClientFactory>().CreateClient("SentryTunnel").Returns(_httpClient);

        var response = await SendAsync(new MemoryStream(Envelope));

        response.StatusCode.Should().Be(StatusCodes.Status502BadGateway);
        _logger.Entries.Should().ContainSingle(entry => entry.Level == SentryLevel.Error)
            .Which.Exception.Should().BeSameAs(exception);
    }

    [Fact]
    public async Task TunnelMiddleware_UploadBreaksOff_Returns400WithoutForwarding()
    {
        var sentry = UseHandlerThatSendsTwice();

        var response = await SendAsync(new BrokenOffStream(Envelope));

        response.StatusCode.Should().Be(StatusCodes.Status400BadRequest);
        sentry.Received.Should().BeEmpty();
    }

    [Fact]
    public async Task TunnelMiddleware_ContentLength_DoesNotSizeTheBuffer()
    {
        var sentry = UseHandlerThatSendsTwice();

        var response = await SendAsync(new MemoryStream(Envelope), contentLength: int.MaxValue + 1L);

        response.StatusCode.Should().Be(StatusCodes.Status200OK);
        sentry.Received.Should().NotBeEmpty();
    }

    private static readonly byte[] Envelope = Encoding.UTF8.GetBytes(
        """
        {"sent_at":"2021-01-01T00:00:00.000Z","dsn":"https://dns@sentry.io/1"}
        {"type":"session"}
        {"sid":"fda00e933162466c849962eaea0cfaff"}
        """);

    private async Task<HttpResponse> SendAsync(Stream body, long? contentLength = null)
    {
        var context = await _host.GetTestServer().SendAsync(context =>
        {
            context.Request.Method = HttpMethods.Post;
            context.Request.Path = "/tunnel";
            context.Request.Body = body;
            context.Request.ContentLength = contentLength;
        });
        return context.Response;
    }

    private SendTwiceHandler UseHandlerThatSendsTwice()
    {
        var handler = new SendTwiceHandler();
        _httpClient = new HttpClient(handler);
        _host.Services.GetRequiredService<IHttpClientFactory>().CreateClient("SentryTunnel").Returns(_httpClient);
        return handler;
    }

    private sealed class SendTwiceHandler : HttpMessageHandler
    {
        public TaskCompletionSource Called { get; } = new();
        public List<byte[]> Received { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Called.TrySetResult();
            for (var attempt = 0; attempt < 2; attempt++)
            {
                using var received = new MemoryStream();
                await request.Content!.CopyToAsync(received, cancellationToken);
                Received.Add(received.ToArray());
            }

            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    private sealed class UnreachableHandler(Exception exception) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromException<HttpResponseMessage>(exception);
    }

    private sealed class BrokenOffStream(byte[] start) : MemoryStream(start)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = await base.ReadAsync(buffer, cancellationToken);
            return read > 0 || buffer.IsEmpty ? read : throw new BadHttpRequestException("Unexpected end of request content.");
        }
    }

    public void Dispose()
    {
        _httpClient.Dispose();
        _httpMessageHandler.Dispose();
        _host.Dispose();
    }
}
