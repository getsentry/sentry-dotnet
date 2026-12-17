#pragma warning disable CS0618

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Sentry.AspNetCore;
using Sentry.AspNetCore.Tests;
using Sentry.AspNetCore.TestUtils;
using Sentry.Extensions.Logging;

// ReSharper disable once CheckNamespace - To test Logger emitting events:
// It filters events coming from 'Sentry.' namespace.
namespace Else.AspNetCore.Tests;

[Collection(nameof(SentrySdkCollection))]
public class IntegrationMockedBackgroundWorker : SentrySdkTestFixture
{
    private IBackgroundWorker Worker { get; set; } = Substitute.For<IBackgroundWorker>();
    protected Action<SentryAspNetCoreOptions> Configure;

    public IntegrationMockedBackgroundWorker(ITestOutputHelper output)
    {
        ConfigureWebHost = builder =>
        {
            _ = builder.UseSentry(options =>
            {
                options.Dsn = ValidDsn;
                options.BackgroundWorker = Worker;
                options.DiagnosticLogger = new TestOutputDiagnosticLogger(output);

                Configure?.Invoke(options);
            });
        };
    }

    [Fact]
    public async Task DisabledSdk_UnhandledException_NoEventCaptured()
    {
        Configure = o =>
        {
            o.FakeSettings();
            o.Dsn = Sentry.SentryConstants.DisableSdkDsnValue;
        };

        Build();
        _ = await HttpClient.GetAsync("/throw");

        _ = Worker.DidNotReceive().EnqueueEnvelope(Arg.Any<Envelope>());
        Assert.False(ServiceProvider.GetRequiredService<IHub>().IsEnabled);
    }

    [Fact]
    public void DisabledSdk_WithLogger_NoEventCaptured()
    {
        Configure = o =>
        {
            o.FakeSettings();
            o.Dsn = Sentry.SentryConstants.DisableSdkDsnValue;
        };

        Build();
        var logger = ServiceProvider.GetRequiredService<ILogger<IntegrationMockedBackgroundWorker>>();
        logger.LogCritical("test");

        _ = Worker.DidNotReceive().EnqueueEnvelope(Arg.Any<Envelope>());
        Assert.False(ServiceProvider.GetRequiredService<IHub>().IsEnabled);
    }

    [Fact]
    public void LogError_ByDefault_EventCaptured()
    {
        const string expectedMessage = "test";

        Build();
        var logger = ServiceProvider.GetRequiredService<ILogger<IntegrationMockedBackgroundWorker>>();
        logger.LogError(expectedMessage);

        _ = Worker.Received(1).EnqueueEnvelope(Arg.Is<Envelope>(e =>
            e.Items
                .Select(i => i.Payload)
                .OfType<JsonSerializable>()
                .Select(i => i.Source)
                .OfType<SentryEvent>()
                .Single()
                .Message
                .Formatted == expectedMessage
        ));
    }

    [Fact]
    public void LogError_WithFormat_EventCaptured()
    {
        const string expectedMessage = "Test {structured} log";
        const int param = 10;

        Build();
        var logger = ServiceProvider.GetRequiredService<ILogger<IntegrationMockedBackgroundWorker>>();
        logger.LogError(expectedMessage, param);

        _ = Worker.Received(1).EnqueueEnvelope(Arg.Is<Envelope>(e =>
            e.Items
                .Select(i => i.Payload)
                .OfType<JsonSerializable>()
                .Select(i => i.Source)
                .OfType<SentryEvent>()
                .Single()
                .Message
                .Formatted == $"Test {param} log"
            &&
            e.Items
                .Select(i => i.Payload)
                .OfType<JsonSerializable>()
                .Select(i => i.Source)
                .OfType<SentryEvent>()
                .Single()
                .Message
                .Message == expectedMessage
        ));
    }

    [Fact]
    public void DiagnosticLogger_DebugEnabled_ReplacedWithMelLogger()
    {
        Configure = o => o.Debug = true;
        Build();
        var options = ServiceProvider.GetRequiredService<IOptions<SentryAspNetCoreOptions>>();
        _ = Assert.IsType<MelDiagnosticLogger>(options.Value.DiagnosticLogger);
    }

    [Fact]
    public void DiagnosticLogger_ByDefault_IsNull()
    {
        Build();
        var options = ServiceProvider.GetRequiredService<IOptions<SentryAspNetCoreOptions>>();
        Assert.Null(options.Value.DiagnosticLogger);
    }

    [Fact]
    public void SentryClient_CaptureMessage_EventCaptured()
    {
        const string expectedMessage = "test";

        Build();
        var client = ServiceProvider.GetRequiredService<ISentryClient>();
        _ = client.CaptureMessage(expectedMessage);

        _ = Worker.Received(1).EnqueueEnvelope(Arg.Is<Envelope>(e =>
            e.Items
                .Select(i => i.Payload)
                .OfType<JsonSerializable>()
                .Select(i => i.Source)
                .OfType<SentryEvent>()
                .Single()
                .Message
                .Message == expectedMessage
        ));
    }

    [Fact]
    public void Hub_CaptureMessage_EventCaptured()
    {
        const string expectedMessage = "test";

        Build();
        var client = ServiceProvider.GetRequiredService<IHub>();
        _ = client.CaptureMessage(expectedMessage);

        _ = Worker.Received(1).EnqueueEnvelope(Arg.Is<Envelope>(e =>
            e.Items
                .Select(i => i.Payload)
                .OfType<JsonSerializable>()
                .Select(i => i.Source)
                .OfType<SentryEvent>()
                .Single()
                .Message
                .Message == expectedMessage
        ));
    }

    [Fact]
    public async Task UnhandledException_AnotherServiceProviderBuiltAndDisposed_EventCaptured()
    {
        IServiceCollection services = null;
        ConfigureServices = s => services = s;
        Build();

        using (var throwaway = services.BuildServiceProvider())
        {
            _ = throwaway.GetRequiredService<IHub>();
        }

        _ = await HttpClient.GetAsync("/throw");

        _ = Worker.Received(1).EnqueueEnvelope(Arg.Is<Envelope>(e =>
            e.Items
                .Select(i => i.Payload)
                .OfType<JsonSerializable>()
                .Select(i => i.Source)
                .OfType<SentryEvent>()
                .Single()
                .Exception
                .Message == "test error"
        ));
    }

    [Fact]
    public async Task UnhandledException_AutoSessionTracking_SessionMarkedUnhandledNotEnded()
    {
        Configure = o => o.AutoSessionTracking = true;

        Build();
        _ = await HttpClient.GetAsync("/throw");

        AssertSessionMarkedUnhandledNotEnded();
    }

    [Fact]
    public async Task UseExceptionHandler_AutoSessionTracking_SessionMarkedUnhandledNotEnded()
    {
        Configure = o => o.AutoSessionTracking = true;
        ConfigureApp = app => app.UseExceptionHandler("/");

        Build();
        _ = await HttpClient.GetAsync("/throw");

        AssertSessionMarkedUnhandledNotEnded();
    }

    [Fact]
    public async Task UseDeveloperExceptionPage_AutoSessionTracking_SessionMarkedUnhandledNotEnded()
    {
        Configure = o => o.AutoSessionTracking = true;
        ConfigureApp = app => app.UseDeveloperExceptionPage();

        Build();
        _ = await HttpClient.GetAsync("/throw");

        AssertSessionMarkedUnhandledNotEnded();
    }

    [Fact]
    public async Task SendDefaultPii_FalseWithoutUserInRequest_NoUserNameSent()
    {
        Configure = o => o.SendDefaultPii = false;

        Build();
        _ = await HttpClient.GetAsync("/throw");

        _ = Worker.Received(1).EnqueueEnvelope(Arg.Is<Envelope>(e =>

            e.Items
                .Select(i => i.Payload)
                .OfType<JsonSerializable>()
                .Select(i => i.Source)
                .OfType<SentryEvent>()
                .Single()
                .User
                .Username == null
        ));
    }

    [Fact]
    public async Task SendDefaultPii_TrueWithoutUserInRequest_NoUserNameSent()
    {
        Configure = o => o.SendDefaultPii = true; // Sentry package will set to Environment.UserName

        Build();
        _ = await HttpClient.GetAsync("/throw");

        _ = Worker.Received(1).EnqueueEnvelope(Arg.Is<Envelope>(e =>
            e.Items
                .Select(i => i.Payload)
                .OfType<JsonSerializable>()
                .Select(i => i.Source)
                .OfType<SentryEvent>()
                .Single()
                .User
                .Username == null
        ));
    }

    [Fact]
    public async Task SendDefaultPii_TrueWithUserInRequest_UserNameSent()
    {
        const string expectedName = "sentry user";
        Configure = o => o.SendDefaultPii = true; // Sentry package will set to Environment.UserName
        ConfigureApp = app =>
        {
            _ = app.Use(async (context, next) =>
            {
                context.User = new GenericPrincipal(new GenericIdentity(expectedName), Array.Empty<string>());
                await next();
            });
        };
        Build();
        _ = await HttpClient.GetAsync("/throw");

        _ = Worker.Received(1).EnqueueEnvelope(Arg.Is<Envelope>(e =>
            e.Items
                .Select(i => i.Payload)
                .OfType<JsonSerializable>()
                .Select(i => i.Source)
                .OfType<SentryEvent>()
                .Single()
                .User
                .Username == expectedName
        ));
    }

    [Fact]
    public void AllSettingsViaJson()
    {
        ConfigureWebHost = b =>
        {
            _ = b.ConfigureAppConfiguration(c =>
            {
                _ = c.SetBasePath(Directory.GetCurrentDirectory()); // fails on net462 without this
                _ = c.AddJsonFile("allsettings.json", optional: false);
            });
            _ = b.UseSentry(o => o.BackgroundWorker = Worker);
        };

        Build();

        var options = ServiceProvider.GetRequiredService<IOptions<SentryAspNetCoreOptions>>().Value;

        Assert.Equal("https://1@sentry.yo/1", options.Dsn);
        Assert.Equal(RequestSize.Always, options.MaxRequestBodySize);
        Assert.True(options.SendDefaultPii);
        Assert.True(options.IncludeActivityData);
        Assert.Equal(LogLevel.Error, options.MinimumBreadcrumbLevel);
        Assert.Equal(LogLevel.Critical, options.MinimumEventLevel);
        Assert.Equal(999, options.MaxBreadcrumbs);
        Assert.Equal(1, options.SampleRate);
        Assert.Equal("7f5d9a1", options.Release);
        Assert.Equal("Staging", options.Environment);
        Assert.Equal(1, options.TracesSampleRate);

        var targets = options.TracePropagationTargets.Select(t => t.ToString());
        Assert.Equal(new[] { "foo", "bar", "^abc.*ghi$" }, targets);
    }

    [Fact]
    public async Task Environment_OnOptions_ValueFromOptions()
    {
        const string expected = "environment";

        Configure = o => o.Environment = expected;

        Build();
        _ = await HttpClient.GetAsync("/throw");

        _ = Worker.Received(1).EnqueueEnvelope(Arg.Is<Envelope>(e =>
            e.Items
                .Select(i => i.Payload)
                .OfType<JsonSerializable>()
                .Select(i => i.Source)
                .OfType<SentryEvent>()
                .Single()
                .Environment == expected
        ));
    }

    [Fact]
    public async Task Environment_NotOnOptions_ValueFromHostingEnvironment()
    {
        const string expected = "environment";
        Build(environment: expected);

        _ = await HttpClient.GetAsync("/throw");

        _ = Worker.Received(1).EnqueueEnvelope(Arg.Is<Envelope>(e =>
            e.Items
                .Select(i => i.Payload)
                .OfType<JsonSerializable>()
                .Select(i => i.Source)
                .OfType<SentryEvent>()
                .Single()
                .Environment == expected
        ));
    }

    [Fact]
    public async Task Environment_BothOnOptionsAndEnvVar_ValueFromOption()
    {
        const string expected = "environment";
        const string other = "other";

        Configure = o =>
        {
            o.Environment = expected;
            o.FakeSettings().EnvironmentVariables["ASPNETCORE_ENVIRONMENT"] = other;
        };

        Build();
        _ = await HttpClient.GetAsync("/throw");

        _ = Worker.Received(1).EnqueueEnvelope(Arg.Is<Envelope>(e =>
            e.Items
                .Select(i => i.Payload)
                .OfType<JsonSerializable>()
                .Select(i => i.Source)
                .OfType<SentryEvent>()
                .Single()
                .Environment == expected
        ));
    }

    [Fact]
    public async Task NotFoundRequest_ByDefault_NoTransactionCaptured()
    {
        Configure = o => o.TracesSampleRate = 1;
        ConfigureApp = app => app.UseSentryTracing();

        Build();
        _ = await HttpClient.GetAsync("/");
        _ = await HttpClient.GetAsync("/missing");

        _ = Worker.Received(1).EnqueueEnvelope(Arg.Is<Envelope>(e => HasTransaction(e, "GET /")));
        _ = Worker.DidNotReceive().EnqueueEnvelope(Arg.Is<Envelope>(e => HasTransaction(e, "GET /missing")));
    }

    [Fact]
    public async Task NotFoundRequest_TraceIgnoreStatusCodesCleared_TransactionCaptured()
    {
        Configure = o =>
        {
            o.TracesSampleRate = 1;
            o.TraceIgnoreStatusCodes.Clear();
        };
        ConfigureApp = app => app.UseSentryTracing();

        Build();
        _ = await HttpClient.GetAsync("/missing");

        _ = Worker.Received(1).EnqueueEnvelope(Arg.Is<Envelope>(e => HasTransaction(e, "GET /missing")));
    }

    [Fact]
    public void LogWarning_ByDefault_NoLogSent()
    {
        var logs = CaptureLogs();

        Build();
        ServiceProvider.GetRequiredService<ILogger<IntegrationMockedBackgroundWorker>>().LogWarning("test");

        logs.Should().BeEmpty();
    }

    [Fact]
    public void LogWarning_EnableLogs_LogSent()
    {
        var logs = CaptureLogs(o => o.EnableLogs = true);

        Build();
        ServiceProvider.GetRequiredService<ILogger<IntegrationMockedBackgroundWorker>>().LogWarning("test");

        logs.Should().ContainSingle().Which.Message.Should().Be("test");
    }

    [Fact]
    public void LogWarning_EnableLogsInConfiguration_LogSent()
    {
        var logs = CaptureLogs();
        var configureWebHost = ConfigureWebHost;
        ConfigureWebHost = builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
                config.AddInMemoryCollection(new Dictionary<string, string> { ["Sentry:EnableLogs"] = "true" }));
            configureWebHost(builder);
        };

        Build();
        ServiceProvider.GetRequiredService<ILogger<IntegrationMockedBackgroundWorker>>().LogWarning("test");

        logs.Should().ContainSingle().Which.Message.Should().Be("test");
    }

    [Fact]
    public void LogWarning_ExplicitLoggingAddSentry_NoLogSent()
    {
        var logs = CaptureLogs();
        var configureWebHost = ConfigureWebHost;
        ConfigureWebHost = builder =>
        {
            builder.ConfigureLogging(logging => logging.AddSentry());
            configureWebHost(builder);
        };

        Build();
        ServiceProvider.GetRequiredService<ILogger<IntegrationMockedBackgroundWorker>>().LogWarning("test");

        logs.Should().BeEmpty();
    }

    private List<SentryLog> CaptureLogs(Action<SentryAspNetCoreOptions> configure = null)
    {
        var logs = new List<SentryLog>();
        Configure = o =>
        {
            o.SetBeforeSendLog(log =>
            {
                logs.Add(log);
                return null;
            });
            configure?.Invoke(o);
        };
        return logs;
    }

    private void AssertSessionMarkedUnhandledNotEnded()
    {
        var hub = ServiceProvider.GetRequiredService<IHub>();
        hub.IsSessionActive.Should().BeTrue();

        hub.EndSession();

        _ = Worker.Received(1).EnqueueEnvelope(Arg.Is<Envelope>(e => EndStatus(e) != null));
        _ = Worker.Received(1).EnqueueEnvelope(Arg.Is<Envelope>(e => EndStatus(e) == SessionEndStatus.Unhandled));
    }

    private static SessionEndStatus? EndStatus(Envelope envelope) =>
        envelope.Items
            .Select(i => i.Payload)
            .OfType<JsonSerializable>()
            .Select(i => i.Source)
            .OfType<SessionUpdate>()
            .SingleOrDefault()?.EndStatus;

    private static bool HasTransaction(Envelope envelope, string name) =>
        envelope.Items
            .Select(i => i.Payload)
            .OfType<JsonSerializable>()
            .Select(i => i.Source)
            .OfType<SentryTransaction>()
            .Any(t => t.Name == name);
}
