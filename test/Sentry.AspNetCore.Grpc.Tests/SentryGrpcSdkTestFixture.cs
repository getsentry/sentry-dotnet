using Grpc.Net.Client;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Hosting;
using Sentry.AspNetCore.TestUtils;

namespace Sentry.AspNetCore.Grpc.Tests;

// Allows integration tests the include the background worker and mock only the gRPC bits
public class SentryGrpcSdkTestFixture : SentrySdkTestFixture
{
    protected Action<SentryAspNetCoreOptions> Configure;

    protected Action<IWebHostBuilder> AfterConfigureBuilder;

    private IHost _sentry;

    public GrpcChannel Channel { get; set; }

    public IReadOnlyCollection<GrpcRequestHandler<TestRequest, TestResponse>> GrpcHandlers { get; set; } = new[]
    {
        new GrpcRequestHandler<TestRequest, TestResponse>
        {
            Method = TestService.Descriptor.FindMethodByName("Test"), Response = new TestResponse()
        },
        new GrpcRequestHandler<TestRequest, TestResponse>
        {
            Method = TestService.Descriptor.FindMethodByName("TestThrow"),
            Handler = (_, _) => throw new Exception("test error")
        }
    };

    protected override void ConfigureBuilder(IWebHostBuilder builder)
    {
        _sentry = FakeSentryGrpcServer.CreateServer<GrpcTestService, TestRequest, TestResponse>(GrpcHandlers);
        var sentryHttpClient = _sentry.GetTestClient();
        _ = builder.UseSentry(sentryBuilder =>
        {
            sentryBuilder.AddGrpc();
            sentryBuilder.AddSentryOptions(options =>
            {
                options.Dsn = ValidDsn;
                options.SentryHttpClientFactory = new DelegateHttpClientFactory(_ => sentryHttpClient);

                Configure?.Invoke(options);
            });
        });

        Channel = GrpcChannel.ForAddress("http://test-server",
            new GrpcChannelOptions { HttpClient = sentryHttpClient });

        AfterConfigureBuilder?.Invoke(builder);
    }

    public override void Dispose()
    {
        base.Dispose();
        _sentry?.Dispose();
    }
}
