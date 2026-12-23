using System.IO.Pipelines;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Sentry.AspNetCore.TestUtils;
using Sentry.AspNetCore.Tunnel;
using Sentry.Internal.Http;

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
    private readonly InMemoryDiagnosticLogger _logger = new();
    private IHost _host;

    private static string Envelope(string dsn) =>
        $$"""
          {"dsn":"{{dsn}}","sent_at":"2026-01-01T00:00:00.000Z"}
          {"type":"session"}
          {"sid":"fda00e933162466c849962eaea0cfaff"}
          """;

    private TestServer CreateServer(Action<SentryAspNetCoreOptions> configureOptions = null)
    {
        _host = TestServerHost.Start(web => web
            .UseSentry(o =>
            {
                o.Dsn = ServerDsn;
                o.Transport = _transport;
                o.CreateHttpMessageHandler = () => _sentry;
                o.TracesSampleRate = 1;
                o.ConfigureTunnel(tunnel =>
                {
                    tunnel.Enabled = true;
                    tunnel.AllowedDsns.Add(BrowserDsn);
                });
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
        return _host.GetTestServer();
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
        forwarded.ContentLength.Should().Be(Encoding.UTF8.GetByteCount(envelope));
        forwarded.ContentType.Should().Be("application/x-sentry-envelope");
    }

    [Fact]
    public async Task Post_NoContentLength_ForwardsBodyWithoutLength()
    {
        await SendTunnelRequestAsync(context => context.Request.ContentLength = null);

        var forwarded = _sentry.Requests.Should().ContainSingle().Subject;
        forwarded.Body.Should().Be(Envelope(BrowserDsn));
        forwarded.ContentLength.Should().BeNull();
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
    [InlineData("not json\n{}", "Invalid envelope")]
    [InlineData("null\n{}", "Invalid envelope: missing header")]
    [InlineData("{}\n{}", "Invalid envelope: missing DSN")]
    [InlineData("""{"dsn":1}""", "Invalid envelope: missing DSN")]
    [InlineData("""{"dsn":"\ud800"}""", "Invalid envelope")]
    public async Task Post_InvalidEnvelopeHeader_Returns400(string body, string expectedMessage)
    {
        var client = CreateServer().CreateClient();

        var response = await client.SendAsync(Post(BrowserTunnelPath, body));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Be(expectedMessage);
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
    public async Task Post_EmptyBody_Returns400()
    {
        var client = CreateServer().CreateClient();

        var response = await client.SendAsync(Post(BrowserTunnelPath, ""));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Be("Invalid envelope");
        _sentry.Requests.Should().BeEmpty();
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
        var clientHeaders = new Dictionary<string, string>
        {
            ["User-Agent"] = "Browser/1.0",
            ["Sec-CH-UA"] = "\"Chromium\";v=\"140\"",
            ["Sec-CH-UA-Model"] = "\"Pixel 9\"",
            ["Sec-CH-UA-Platform"] = "\"Android\"",
            ["Sec-CH-UA-Platform-Version"] = "\"16.0.0\"",
            ["Origin"] = "https://app.example.com",
            ["Referer"] = "https://app.example.com/page",
            ["CF-Connecting-IP"] = "203.0.113.1",
            ["X-Vercel-Forwarded-For"] = "203.0.113.2",
        };

        await SendTunnelRequestAsync(context =>
        {
            foreach (var (name, value) in clientHeaders)
            {
                context.Request.Headers[name] = value;
            }

            context.Request.Headers.Cookie = "session=secret";
        });

        var headers = ForwardedHeaders();
        using (new AssertionScope())
        {
            foreach (var (name, value) in clientHeaders)
            {
                headers.Should().Contain(name, value);
            }

            headers.Should().NotContainKey("Cookie");
        }
    }

    [Fact]
    public async Task Post_NonAsciiClientHeader_IsLeftOut()
    {
        await SendTunnelRequestAsync(context =>
        {
            context.Request.Headers.UserAgent = "Bröwser/1.0";
            context.Request.Headers.Origin = "https://app.example.com";
        });

        ForwardedHeaders().Should().NotContainKey("User-Agent", "HttpClient would refuse to send the request")
            .And.ContainKey("Origin");
    }

    [Theory]
    [InlineData("203.0.113.7", "203.0.113.7, 10.0.0.1")]
    [InlineData(null, "10.0.0.1")]
    public async Task Post_ForwardedFor_AppendsRemoteIp(string forwardedFor, string expected)
    {
        await SendTunnelRequestAsync(context =>
        {
            if (forwardedFor is not null)
            {
                context.Request.Headers["X-Forwarded-For"] = forwardedFor;
            }

            context.Connection.RemoteIpAddress = IPAddress.Parse("10.0.0.1");
        });

        ForwardedHeaders().Should().Contain("X-Forwarded-For", expected);
    }

    [Theory]
    [InlineData("203.0.113.1", "203.0.113.2", "203.0.113.3", "203.0.113.1")]
    [InlineData(null, "203.0.113.2", "203.0.113.3", "203.0.113.2")]
    [InlineData(null, null, "203.0.113.3", "203.0.113.3")]
    [InlineData(null, null, null, "10.0.0.1")]
    public async Task Post_SentryForwardedFor_IsTheClientIpRelayPrefers(
        string cfConnectingIp, string vercelForwardedFor, string forwardedFor, string expected)
    {
        await SendTunnelRequestAsync(context =>
        {
            foreach (var (name, value) in new[]
                     {
                         ("CF-Connecting-IP", cfConnectingIp),
                         ("X-Vercel-Forwarded-For", vercelForwardedFor),
                         ("X-Forwarded-For", forwardedFor),
                     })
            {
                if (value is not null)
                {
                    context.Request.Headers[name] = value;
                }
            }

            context.Connection.RemoteIpAddress = IPAddress.Parse("10.0.0.1");
        });

        ForwardedHeaders().Should().Contain("X-Sentry-Forwarded-For", expected);
    }

    [Fact]
    public async Task Post_NoClientIp_SendsNoForwardedForHeaders()
    {
        await SendTunnelRequestAsync(context => context.Connection.RemoteIpAddress = null);

        ForwardedHeaders().Should().NotContainKeys("X-Forwarded-For", "X-Sentry-Forwarded-For");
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
        var client = CreateServer(o => o.ConfigureTunnel(tunnel => tunnel.Enabled = false)).CreateClient();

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
        var client = CreateServer(o => o.ConfigureTunnel(tunnel => tunnel.BasePath = basePath)).CreateClient();

        var underBasePath = await client.SendAsync(Post("/app" + BrowserTunnelPath, Envelope(BrowserDsn)));
        var withoutBasePath = await client.SendAsync(Post(BrowserTunnelPath, Envelope(BrowserDsn)));

        underBasePath.StatusCode.Should().Be(HttpStatusCode.OK);
        ((int)withoutBasePath.StatusCode).Should().Be(AppStatusCode);
    }

    [Fact]
    public async Task Post_TunnelRequest_RecordsNoTransaction()
    {
        var client = CreateServer().CreateClient();

        await client.SendAsync(Post(BrowserTunnelPath, Envelope(BrowserDsn)));
        await client.SendAsync(Post("/other", Envelope(BrowserDsn)));
        await _host.StopAsync();

        _transport.Payloads.OfType<JsonSerializable>().Select(p => p.Source).OfType<SentryTransaction>()
            .Should().ContainSingle().Which.Request.Url.Should().EndWith("/other");
    }

    [Theory]
    [InlineData(ServerTunnelPath, false)]
    [InlineData("/other", true)]
    public async Task InvokeAsync_DropsOnlyTheTunnelRequestActivity(string path, bool expectedRecorded)
    {
        using var tunnel = CreateTunnel();
        var context = CreateTunnelContext();
        context.Request.Path = path;
        using var activity = new Activity("Microsoft.AspNetCore.Hosting.HttpRequestIn").Start();
        activity.ActivityTraceFlags = ActivityTraceFlags.Recorded;
        activity.IsAllDataRequested = true;

        await tunnel.InvokeAsync(context, _ => Task.CompletedTask);

        activity.Recorded.Should().Be(expectedRecorded);
        activity.IsAllDataRequested.Should().Be(expectedRecorded);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InvokeAsync_EnvelopeHeaderSplitAcrossReads_ForwardsWholeEnvelope(bool appStopsInBetween)
    {
        using var tunnel = CreateTunnel();
        var envelope = Encoding.UTF8.GetBytes(Envelope(ServerDsn));
        var body = new Pipe();
        var context = CreateTunnelContext();
        context.Features.Set<IRequestBodyPipeFeature>(new PipeBody(body.Reader));
        await body.Writer.WriteAsync(envelope.AsMemory(0, 10));

        var forward = tunnel.InvokeAsync(context, NotATunnelRequest);
        if (appStopsInBetween)
        {
            body.Reader.CancelPendingRead(); // as Kestrel does
        }

        await body.Writer.WriteAsync(envelope.AsMemory(10));
        await body.Writer.CompleteAsync();
        await forward;

        _sentry.Requests.Should().ContainSingle().Which.Body.Should().Be(Envelope(ServerDsn));
    }

    [Fact]
    public async Task InvokeAsync_EndlessEnvelopeHeader_Returns400WithoutWaitingForTheEnd()
    {
        using var tunnel = CreateTunnel();
        var body = new Pipe(new PipeOptions(pauseWriterThreshold: 0));
        var context = CreateTunnelContext();
        context.Features.Set<IRequestBodyPipeFeature>(new PipeBody(body.Reader));
        await body.Writer.WriteAsync(new byte[64 * 1024 + 1]);

        await tunnel.InvokeAsync(context, NotATunnelRequest).WaitAsync(TimeSpan.FromSeconds(10));

        context.Response.StatusCode.Should().Be(StatusCodes.Status400BadRequest);
    }

    [Fact]
    public async Task InvokeAsync_ClientGoneWhileForwarding_DoesNotAnswer502()
    {
        using var clientGone = new CancellationTokenSource();
        _sentry.Response = () =>
        {
            clientGone.Cancel();
            throw new HttpRequestException("connection reset");
        };
        using var tunnel = CreateTunnel();
        var context = CreateTunnelContext();
        context.RequestAborted = clientGone.Token;

        await tunnel.InvokeAsync(context, NotATunnelRequest);

        context.Response.StatusCode.Should().NotBe(StatusCodes.Status502BadGateway);
    }

    [Fact]
    public async Task InvokeAsync_ClientGoneWhileForwarding_KeepsForwarding()
    {
        using var clientGone = new CancellationTokenSource();
        var forwardCancelled = true;
        using var tunnel = CreateTunnel(new StubHandler((_, forwardToken) =>
        {
            clientGone.Cancel();
            forwardCancelled = forwardToken.IsCancellationRequested;
            return Task.CompletedTask;
        }));
        var context = CreateTunnelContext();
        context.RequestAborted = clientGone.Token;

        await tunnel.InvokeAsync(context, NotATunnelRequest);

        forwardCancelled.Should().BeFalse();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Kestrel_ForwardTimesOutDuringUpload_CapturesNoErrorEvent(bool handlerCopiesBody)
    {
        var errors = new ConcurrentQueue<SentryEvent>();
        _host = new HostBuilder()
            .ConfigureWebHost(web => web
                .UseKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0))
                .UseSentry(o =>
                {
                    o.Dsn = ServerDsn;
                    o.Transport = _transport;
                    o.CreateHttpMessageHandler = () => new StubHandler(async (request, _) =>
                    {
                        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
                        if (handlerCopiesBody)
                        {
                            await request.Content!.CopyToAsync(Stream.Null, timeout.Token);
                        }
                        else
                        {
                            var body = await request.Content!.ReadAsStreamAsync(timeout.Token);
                            await body.ReadExactlyAsync(new byte[1000], timeout.Token);
                        }
                    });
                    o.ConfigureTunnel(tunnel => tunnel.Enabled = true);
                    o.DisableAppDomainProcessExitFlush();
                    o.SetBeforeSend((e, _) =>
                    {
                        errors.Enqueue(e);
                        return null;
                    });
                })
                .Configure(_ => { }))
            .Build();
        await _host.StartAsync();

        string statusLine;
        using (var browser = new TcpClient())
        {
            await browser.ConnectAsync(IPAddress.Loopback, KestrelAddress().Port);
            var unfinishedUpload = $"POST {ServerTunnelPath} HTTP/1.1\r\nHost: localhost\r\nContent-Length: 1000\r\n\r\n{Envelope(ServerDsn)}";
            await browser.GetStream().WriteAsync(Encoding.UTF8.GetBytes(unfinishedUpload));
            using var response = new StreamReader(browser.GetStream());
            statusLine = await response.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30));
            browser.Client.Shutdown(SocketShutdown.Send);
            // Kestrel closes or resets the connection once it's done with the request.
            await Record.ExceptionAsync(() => response.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(30)));
        }
        await _host.StopAsync();

        statusLine.Should().Be("HTTP/1.1 502 Bad Gateway");
        errors.Should().BeEmpty();
    }

    public static TheoryData<Exception, bool> BrowserLeaves()
    {
        var data = new TheoryData<Exception, bool>();
        foreach (var exception in new Exception[]
                 {
                     new ConnectionResetException("reset"),
                     new IOException("SslStream throws this when the connection closes in the middle of a TLS record"),
                     new SocketException((int)SocketError.HostUnreachable),
                     new TaskCanceledException("Kestrel throws this when it has aborted the connection"),
                 })
        {
            data.Add(exception, true);
            data.Add(exception, false);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(BrowserLeaves), DisableDiscoveryEnumeration = true)]
    public async Task InvokeAsync_BrowserLeavesDuringUpload_AbortsRequest(Exception exception, bool afterHeader)
    {
        var lifetime = Substitute.For<IHttpRequestLifetimeFeature>();

        var response = await UploadThatFailsAsync(exception, afterHeader, lifetime);

        lifetime.Received().Abort();
        response.StatusCode.Should().NotBe(StatusCodes.Status502BadGateway);
        _logger.Entries.Should().Contain(entry => entry.Args.Contains(exception.Message));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InvokeAsync_BodyCannotBeDecompressed_Returns502(bool afterHeader)
    {
        var lifetime = Substitute.For<IHttpRequestLifetimeFeature>();

        var response = await UploadThatFailsAsync(new InvalidDataException("not gzip"), afterHeader, lifetime);

        lifetime.DidNotReceive().Abort();
        response.StatusCode.Should().Be(StatusCodes.Status502BadGateway);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InvokeAsync_ServerRejectsBody_Returns400(bool afterHeader)
    {
        var lifetime = Substitute.For<IHttpRequestLifetimeFeature>();

        var response = await UploadThatFailsAsync(new BadHttpRequestException("too large"), afterHeader, lifetime);

        lifetime.DidNotReceive().Abort();
        response.StatusCode.Should().Be(StatusCodes.Status400BadRequest);
    }

    private async Task<HttpResponse> UploadThatFailsAsync(
        Exception exception,
        bool afterHeader,
        IHttpRequestLifetimeFeature lifetime)
    {
        var body = new Pipe();
        using var tunnel = CreateTunnel(new StubHandler(async (request, _) =>
        {
            await body.Writer.CompleteAsync(exception);
            await request.Content!.CopyToAsync(Stream.Null);
        }));
        var context = CreateTunnelContext();
        context.Features.Set(lifetime);
        context.Features.Set<IRequestBodyPipeFeature>(new PipeBody(body.Reader));
        await body.Writer.WriteAsync(Encoding.UTF8.GetBytes(Envelope(ServerDsn)));
        if (!afterHeader)
        {
            await body.Writer.CompleteAsync(exception);
        }

        await tunnel.InvokeAsync(context, NotATunnelRequest).WaitAsync(TimeSpan.FromSeconds(10));

        return context.Response;
    }

    [Theory]
    [InlineData(nameof(HttpContent.CopyTo))]
    [InlineData(nameof(HttpContent.CopyToAsync))]
    [InlineData(nameof(HttpContent.ReadAsStream))]
    [InlineData(nameof(HttpContent.ReadAsStreamAsync))]
    public async Task InvokeAsync_HandlerReadsContent_GetsWholeEnvelope(string method)
    {
        using var received = new MemoryStream();
        using var tunnel = CreateTunnel(new StubHandler(async (request, _) =>
        {
            var content = request.Content!;
            switch (method)
            {
                case nameof(HttpContent.CopyTo):
                    content.CopyTo(received, null, CancellationToken.None);
                    break;
                case nameof(HttpContent.CopyToAsync):
                    await content.CopyToAsync(received);
                    break;
                case nameof(HttpContent.ReadAsStream):
                    content.ReadAsStream().CopyTo(received, bufferSize: 7);
                    break;
                case nameof(HttpContent.ReadAsStreamAsync):
                    await (await content.ReadAsStreamAsync()).CopyToAsync(received);
                    break;
            }
        }));

        await tunnel.InvokeAsync(CreateTunnelContext(), NotATunnelRequest);

        Encoding.UTF8.GetString(received.ToArray()).Should().Be(Envelope(ServerDsn));
    }

    [Fact]
    public async Task InvokeAsync_ForwardTimesOutAsBrowserLeaves_DoesNotThrowFromTheTimeout()
    {
        var pendingRead = new TaskCompletionSource<ReadResult>();
        var envelope = new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes(Envelope(ServerDsn)));
        var body = Substitute.ForPartsOf<PipeReader>();
        body.ReadAsync(Arg.Any<CancellationToken>()).Returns(
            new ValueTask<ReadResult>(new ReadResult(envelope, isCanceled: false, isCompleted: false)),
            new ValueTask<ReadResult>(pendingRead.Task));
        body.When(b => b.CancelPendingRead()).Do(_ => throw new TaskCanceledException("Kestrel does this too"));
        Exception thrownFromTimeout = null;
        using var tunnel = CreateTunnel(new StubHandler(async (request, _) =>
        {
            using var timeout = new CancellationTokenSource();
            var upload = request.Content!.CopyToAsync(Stream.Null, timeout.Token);
            thrownFromTimeout = Record.Exception(timeout.Cancel);
            pendingRead.SetException(new ConnectionResetException("reset"));
            await upload;
        }));
        var context = CreateTunnelContext();
        context.Features.Set<IRequestBodyPipeFeature>(new PipeBody(body));

        await tunnel.InvokeAsync(context, NotATunnelRequest);

        body.Received().CancelPendingRead();
        thrownFromTimeout.Should().BeNull("a timeout calls this on a timer thread, where an exception ends the process");
    }

    [Fact]
    public void Create_InvalidAllowedDsn_IsSkipped()
    {
        var options = new SentryAspNetCoreOptions { Dsn = ServerDsn, Tunnel = { AllowedDsns = ["not a dsn", BrowserDsn] } };

        using var tunnel = ManagedTunnel.Create(options)!;

        tunnel.Paths.Should().BeEquivalentTo(ServerTunnelPath, BrowserTunnelPath);
    }

    [Fact]
    public void CreateClient_Timeout_IsTheSpecLimit()
    {
        using var client = ManagedTunnel.CreateClient(new SentryAspNetCoreOptions());

        client.Timeout.Should().Be(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task CreateClient_NoSuppliedHandler_SendsNoTraceHeadersOrCookies()
    {
        var requestHeaders = new ConcurrentQueue<string[]>();
        _host = new HostBuilder()
            .ConfigureWebHost(web => web
                .UseKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0))
                .Configure(app => app.Run(context =>
                {
                    requestHeaders.Enqueue(context.Request.Headers.Keys.ToArray());
                    context.Response.Cookies.Append("sticky", "session");
                    return Task.CompletedTask;
                })))
            .Build();
        await _host.StartAsync();
        using var client = ManagedTunnel.CreateClient(new SentryAspNetCoreOptions { HttpProxy = new WebProxy(KestrelAddress()) });
        using var activity = new Activity("request").Start();

        using var first = await client.PostAsync("http://sentry.invalid/", null);
        using var second = await client.PostAsync("http://sentry.invalid/", null);

        requestHeaders.Should().HaveCount(2).And.AllSatisfy(names => names.Should().NotContain(["traceparent", "Cookie"]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CreateClient_HandlerSharedWithTransport_WorksForBoth(bool tunnelFirst)
    {
        var handler = new HttpClientHandler();
        var options = new SentryAspNetCoreOptions
        {
            HttpProxy = new WebProxy("http://127.0.0.1:1"),
            CreateHttpMessageHandler = () => handler,
        };
        var createTunnelClient = () => ManagedTunnel.CreateClient(options);
        var createTransportClient = () => new DefaultSentryHttpClientFactory().Create(options);
        var (createFirst, createSecond) = tunnelFirst
            ? (createTunnelClient, createTransportClient)
            : (createTransportClient, createTunnelClient);

        using var first = createFirst();
        // From here on, the handler can't be changed anymore.
        await Record.ExceptionAsync(() => first.GetAsync("http://sentry.invalid/"));
        using var second = createSecond();

        handler.Proxy.Should().Be(options.HttpProxy);
        handler.AutomaticDecompression.Should().Be(options.DecompressionMethods);
    }

    [Fact]
    public void Dispose_SuppliedHandler_IsLeftUndisposed()
    {
        var tunnel = CreateTunnel();

        tunnel.Dispose();

        _sentry.IsDisposed.Should().BeFalse();
    }

    [Fact]
    public void Create_NoDsn_ReturnsNull()
    {
        var options = new SentryAspNetCoreOptions { Dsn = SentryConstants.DisableSdkDsnValue };

        ManagedTunnel.Create(options).Should().BeNull();
    }

    [Fact]
    public void Create_HandlerCannotBeCreated_ReturnsNull()
    {
        var options = new SentryAspNetCoreOptions
        {
            Dsn = ServerDsn,
            CreateHttpMessageHandler = () => throw new InvalidOperationException("certificate not found"),
        };

        ManagedTunnel.Create(options).Should().BeNull();
    }

    private Uri KestrelAddress() =>
        new(_host.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());

    private ManagedTunnel CreateTunnel(HttpMessageHandler handler = null) =>
        ManagedTunnel.Create(new SentryAspNetCoreOptions
        {
            Dsn = ServerDsn,
            Debug = true,
            DiagnosticLogger = _logger,
            CreateHttpMessageHandler = () => handler ?? _sentry,
        })!;

    private static DefaultHttpContext CreateTunnelContext()
    {
        var envelope = Encoding.UTF8.GetBytes(Envelope(ServerDsn));
        return new DefaultHttpContext
        {
            Request =
            {
                Method = HttpMethods.Post,
                Path = ServerTunnelPath,
                Body = new MemoryStream(envelope),
                ContentLength = envelope.Length,
            },
        };
    }

    private static Task NotATunnelRequest(HttpContext context) =>
        throw new InvalidOperationException("The tunnel passed its own request on to the app.");

    private Task SendTunnelRequestAsync(Action<HttpContext> configure)
    {
        var envelope = Encoding.UTF8.GetBytes(Envelope(BrowserDsn));
        return CreateServer().SendAsync(context =>
        {
            context.Request.Method = HttpMethods.Post;
            context.Request.Path = BrowserTunnelPath;
            context.Request.Body = new MemoryStream(envelope);
            context.Request.ContentLength = envelope.Length;
            configure(context);
        });
    }

    private Dictionary<string, string> ForwardedHeaders() => _sentry.Requests.Should().ContainSingle().Subject.Headers;

    public void Dispose()
    {
        _host?.Dispose();
        SentrySdk.Close();
    }

    private sealed class PipeBody(PipeReader reader) : IRequestBodyPipeFeature
    {
        public PipeReader Reader => reader;
    }

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task> send) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            await send(request, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    private sealed class SentryStub : HttpMessageHandler
    {
        public const string ResponseBody = """{"id":"fda00e933162466c849962eaea0cfaff"}""";

        public record ForwardedRequest(
            string Url, string Body, long? ContentLength, string ContentType, Dictionary<string, string> Headers);

        public List<ForwardedRequest> Requests { get; } = new();

        public bool IsDisposed { get; private set; }

        public Func<HttpResponseMessage> Response { get; set; } = () => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(ResponseBody, Encoding.UTF8, "application/json"),
        };

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var contentLength = request.Content!.Headers.ContentLength;
            Requests.Add(new ForwardedRequest(
                request.RequestUri!.AbsoluteUri,
                await request.Content.ReadAsStringAsync(cancellationToken),
                contentLength,
                request.Content.Headers.ContentType?.MediaType,
                request.Headers.ToDictionary(h => h.Key, h => string.Join(", ", h.Value), StringComparer.OrdinalIgnoreCase)));
            return Response();
        }

        protected override void Dispose(bool disposing)
        {
            IsDisposed = true;
            base.Dispose(disposing);
        }
    }
}
