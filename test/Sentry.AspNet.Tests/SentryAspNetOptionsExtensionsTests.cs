using Sentry.AspNet.Internal;
using Sentry.Internal;

namespace Sentry.AspNet.Tests;

#nullable enable

public class SentryAspNetOptionsExtensionsTests :
    HttpContextTest
{
    [Fact]
    public void AddAspNet_EventProcessorsContainBodyExtractor()
    {
        // Arrange
        var sut = new SentryOptions();

        // Act
        sut.AddAspNet();

        // Assert
        var processor = sut.EventProcessors.Select(x => x.Lazy.Value).OfType<SystemWebRequestEventProcessor>().FirstOrDefault();
        Assert.NotNull(processor);

        var extractor = Assert.IsType<RequestBodyExtractionDispatcher>(processor.PayloadExtractor);
        Assert.Contains(extractor.Extractors, p => p.GetType() == typeof(FormRequestPayloadExtractor));
        Assert.Contains(extractor.Extractors, p => p.GetType() == typeof(DefaultRequestPayloadExtractor));
    }

    [Fact]
    public void AddAspNet_RegistersTraceIgnoreStatusCodeTransactionProcessor()
    {
        var options = new SentryOptions();
        options.AddAspNet();
        Assert.Contains(options.GetAllTransactionProcessors(), p => p is TraceIgnoreStatusCodeTransactionProcessor);
    }

    [Fact]
    public void AddAspNet_Sdk_IsAspNet()
    {
        var options = new SentryOptions();
        options.AddAspNet();
        Assert.Equal("sentry.dotnet.aspnet", options.ScopeDefaults.Sdk.Name);
    }

    [Fact]
    public void AddAspNet_AttachServerNameFalse_LogsIncludeMachineName()
    {
        var options = new SentryOptions { AttachServerName = false };
        options.ConfigureDataCollection();
        options.AddAspNet();
        var log = new SentryLog(DateTimeOffset.UtcNow, SentryId.Create(), SentryLogLevel.Info, "message");

        log.SetDefaultAttributes(options, new Scope(options));

        Assert.True(log.TryGetAttribute("server.address", out var serverAddress));
        Assert.Equal(Environment.MachineName, serverAddress);
    }

    [Fact]
    public void AddAspNet_UsedMoreThanOnce_RegisterOnce()
    {
        var options = new SentryOptions();

        options.AddAspNet();
        options.AddAspNet();

        Assert.Single(options.EventProcessors, x => x.Lazy.Value is SystemWebRequestEventProcessor);
    }

    [Fact]
    public void AddAspNet_UsedMoreThanOnce_LogWarning()
    {
        var options = new SentryOptions();
        var logger = new InMemoryDiagnosticLogger();

        options.DiagnosticLogger = logger;
        options.Debug = true;

        options.AddAspNet();
        options.AddAspNet();

        Assert.Single(logger.Entries, x => x.Level == SentryLevel.Warning
                                           && x.Message.Contains("Subsequent call will be ignored."));
    }
}
