using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RequestDecompression;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Sentry.AspNetCore.TestUtils;

namespace Sentry.AspNetCore.Tests.RequestDecompressionMiddleware;

public class RequestDecompressionMiddlewareTests : IDisposable
{
    private class Fixture : IDisposable
    {
        private IHost _host;
        private IHost _sentry;
        private HttpClient _client;
        private IRequestDecompressionProvider _provider;
        public Exception LastException { get; private set; }
        public Action<SentryAspNetCoreOptions> ConfigureOptions { get; set; } = _ => { };

        private void ConfigureWebHost(IWebHostBuilder builder)
        {
            var exceptionProcessor = Substitute.For<ISentryEventExceptionProcessor>();
            exceptionProcessor.Process(Arg.Do<Exception>(e => LastException = e),
                Arg.Any<SentryEvent>());

            _sentry = FakeSentryServer.CreateServer();
            var sentryHttpClient = _sentry.GetTestClient();
            builder
                .ConfigureServices(services =>
                {
                    services.AddRouting();
                    if (_provider is not null)
                    {
                        services.AddSingleton(_provider);
                    }
                    else
                    {
                        services.AddRequestDecompression();
                    }
                })
                .UseSentry(o =>
                {
                    o.Dsn = ValidDsn;
                    o.MaxRequestBodySize = RequestSize.Always;
                    o.SentryHttpClientFactory = new DelegateHttpClientFactory(_ => sentryHttpClient);
                    o.AddExceptionProcessor(exceptionProcessor);
                    ConfigureOptions(o);
                })
                .Configure(app =>
                {
                    app.UseRouting();
                    app.UseEndpoints(endpoints =>
                    {
                        endpoints.MapPost("/echo", async context =>
                        {
                            using var reader = new StreamReader(context.Request.Body, Encoding.UTF8);
                            var body = await reader.ReadToEndAsync();
                            await context.Response.WriteAsync(body);
                        });
                    });
                });
        }

        public void UseFakeDecompressionProvider()
        {
            _provider = new FlakyDecompressionProvider();
        }

        private class FlakyDecompressionProvider : IRequestDecompressionProvider
        {
            public Stream GetDecompressionStream(HttpContext context)
            {
                // Simulate a decompression error
                throw new InvalidDataException("Flaky decompression error");
            }
        }

        public HttpClient GetSut()
        {
            _host = TestServerHost.Start(ConfigureWebHost);
            _client = _host.GetTestClient();
            return _client;
        }

        public void Dispose()
        {
            _client.Dispose();
            _host.Dispose();
            SentrySdk.Close();
            _sentry.Dispose();
        }
    }

    private readonly Fixture _fixture = new();

    public void Dispose()
    {
        _fixture.Dispose();
    }

    [Fact]
    public async Task AddRequestDecompression_PlainBodyContent_IsUnaltered()
    {
        var client = _fixture.GetSut();

        var json = "{\"Foo\":\"Bar\"}";
        var content = new StringContent(json, Encoding.UTF8, "application/json");

        var response = await client.PostAsync("/echo", content);
        var responseBody = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(json, responseBody);
    }

    [Fact]
    public async Task AddRequestDecompression_CompressedBodyContent_IsDecompressed()
    {
        var client = _fixture.GetSut();

        var json = "{\"Foo\":\"Bar\"}";
        var gzipped = CompressGzip(json);
        var content = new ByteArrayContent(gzipped);
        content.Headers.Add("Content-Encoding", "gzip");
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

        var response = await client.PostAsync("/echo", content);
        var responseBody = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(json, responseBody);
    }

    [Fact]
    public async Task DecompressionError_SentryCapturesException()
    {
        // Arrange
        _fixture.UseFakeDecompressionProvider();
        var client = _fixture.GetSut();

        var json = "{\"Foo\":\"Bar\"}";
        var gzipped = CompressGzip(json);
        var content = new ByteArrayContent(gzipped);
        content.Headers.Add("Content-Encoding", "gzip");
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

        // Act
        try
        {
            _ = await client.PostAsync("/echo", content);
        }
        catch
        {
            // We're expecting an exception here... what we're interested in is what happens on the server
        }

        // Assert
        using (new AssertionScope())
        {
            _fixture.LastException.Should().NotBeNull();
            _fixture.LastException?.Message.Should().Be("Flaky decompression error");
        }
    }

    [Fact]
    public async Task DecompressionError_AutoSessionTracking_SessionMarkedUnhandledNotEnded()
    {
        // Arrange
        var worker = new FakeBackgroundWorker();
        _fixture.UseFakeDecompressionProvider();
        _fixture.ConfigureOptions = o =>
        {
            o.AutoSessionTracking = true;
            o.BackgroundWorker = worker;
        };
        var client = _fixture.GetSut();

        var content = new ByteArrayContent(CompressGzip("{\"Foo\":\"Bar\"}"));
        content.Headers.Add("Content-Encoding", "gzip");

        // Act
        var act = () => client.PostAsync("/echo", content);

        // Assert
        await act.Should().ThrowAsync<InvalidDataException>();
        SentrySdk.IsSessionActive.Should().BeTrue();

        SentrySdk.EndSession();

        worker.Envelopes
            .SelectMany(e => e.Items)
            .Select(i => i.Payload)
            .OfType<JsonSerializable>()
            .Select(p => p.Source)
            .OfType<SessionUpdate>()
            .Where(s => s.EndStatus != null)
            .Should().ContainSingle()
            .Which.EndStatus.Should().Be(SessionEndStatus.Unhandled);
    }

    [Fact]
    public async Task DataCollectionExcludesIncomingRequest_DecompressionMiddlewareNotAdded()
    {
        _fixture.UseFakeDecompressionProvider();
        _fixture.ConfigureOptions = o =>
            o.ConfigureDataCollection(dataCollection => dataCollection.HttpBodies = HttpBodyTypes.OutgoingRequest);
        var client = _fixture.GetSut();

        var content = new ByteArrayContent(CompressGzip("{\"Foo\":\"Bar\"}"));
        content.Headers.Add("Content-Encoding", "gzip");
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

        var response = await client.PostAsync("/echo", content);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        _fixture.LastException.Should().BeNull();
    }

    private static byte[] CompressGzip(string str)
    {
        var bytes = Encoding.UTF8.GetBytes(str);
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            gzip.Write(bytes, 0, bytes.Length);
        }
        return output.ToArray();
    }
}
