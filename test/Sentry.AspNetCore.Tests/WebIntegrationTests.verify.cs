using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Sentry.AspNetCore.TestUtils;

namespace Sentry.AspNetCore.Tests;

public class WebIntegrationTests
{
    private readonly TestOutputDiagnosticLogger _logger;

    public WebIntegrationTests(ITestOutputHelper output)
    {
        _logger = new(output);
    }

    [Fact]
    public async Task Versioning()
    {
        // Arrange
        var transport = new RecordingTransport();
        using var host = TestServerHost.Start(
            web => web
                .UseSentry(o =>
                {
                    o.Dsn = ValidDsn;
                    o.TracesSampleRate = 1;
                    o.Transport = transport;
                    o.Debug = true;
                    o.DiagnosticLogger = _logger;

                    // Disable process exit flush to resolve "There is no currently active test." errors.
                    o.DisableAppDomainProcessExitFlush();
                })
                .ConfigureServices(services =>
                {
                    services.AddRouting();

                    var controllers = services.AddControllers();
                    controllers.UseSpecificControllers(typeof(VersionController));

                    services.AddApiVersioning(versioningOptions =>
                    {
                        versioningOptions.DefaultApiVersion = new ApiVersion(1, 0);
                        versioningOptions.AssumeDefaultVersionWhenUnspecified = true;
                        versioningOptions.ReportApiVersions = true;
                    });
                })
                .Configure(app =>
                {
                    app.UseRouting();
                    app.UseEndpoints(routeBuilder => routeBuilder.MapControllers());
                }));

        var client = host.GetTestClient();

        // Act
        var result = await client.GetStringAsync("/v1.1/Target");

        // stopping the host will ultimately trigger the background worker to flush
        await host.StopAsync();

        await Verify(new { result, transport.Payloads })
            .IgnoreStandardSentryMembers()
            .ScrubAspMembers()
            // How many logs ASP.NET Core's own infrastructure emits per request is not deterministic.
            .IgnoreMembers<StructuredLog>(_ => _.Length)
            .UniqueForTargetFrameworkAndVersion();
    }

    [ApiController]
    [Route("v{version:apiVersion}/Target")]
    [ApiVersion("1.1")]
    public class VersionController : ControllerBase
    {
        [HttpGet]
        public string Method()
        {
            return "Hello world";
        }
    }

    [Fact]
    public async Task PreFlightIgnoresTransaction()
    {
        // Arrange
        var transport = new RecordingTransport();
        using var host = TestServerHost.Start(
            web => web
                .UseSentry(o =>
                {
                    o.Dsn = ValidDsn;
                    o.TracesSampleRate = 1;
                    o.Transport = transport;
                    o.Debug = true;
                    o.DiagnosticLogger = _logger;

                    // Disable process exit flush to resolve "There is no currently active test." errors.
                    o.DisableAppDomainProcessExitFlush();
                })
                .ConfigureServices(services =>
                {
                    services.AddRouting();
                    services.AddCors(options =>
                    {
                        options.AddDefaultPolicy(
                            builder =>
                            {
                                builder.AllowAnyOrigin();
                                builder.AllowAnyHeader();
                                builder.AllowAnyMethod();
                            });
                    });

                    var controllers = services.AddControllers();
                    controllers.UseSpecificControllers(typeof(TransactionController));
                })
                .Configure(app =>
                {
                    app.UseRouting();
                    app.UseCors();
                    app.UseEndpoints(_ => _.MapControllers());
                }));

        var client = host.GetTestClient();

        // Act
        var request = new HttpRequestMessage(HttpMethod.Options, "/Target");
        request.Headers.Add("Access-Control-Request-Headers", "origin");
        request.Headers.Add("Access-Control-Request-Method", "GET");
        request.Headers.Add("Origin", "https://sentry.io/foo");
        var result = await client.SendAsync(request);

        // stopping the host will ultimately trigger the background worker to flush
        await host.StopAsync();

        // No transaction should be recorded for pre-flight/options requests
        // See: https://github.com/getsentry/sentry-dotnet/issues/1835#issuecomment-1239546099
        // Other signals (logs, client reports, ...) are captured as usual - only transactions matter here.
        transport.Envelopes
            .SelectMany(envelope => envelope.Items)
            .Where(item => item.TryGetType() == EnvelopeItem.TypeValueTransaction)
            .Should().BeEmpty();
    }

    [ApiController]
    [Route("Target")]
    public class TransactionController : ControllerBase
    {
        [HttpGet]
        public string Method()
        {
            SentrySdk.ConfigureScope(scope => scope.TransactionName = "TheTransaction");
            return "Hello world";
        }
    }
}
