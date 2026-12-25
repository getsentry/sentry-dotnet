using Microsoft.Extensions.Options;

namespace Sentry.AspNetCore.Tests;

public class AspNetCoreEventProcessorTests
{
    private readonly SentryAspNetCoreOptions _options = new();
    private readonly AspNetCoreEventProcessor _sut;

    public AspNetCoreEventProcessorTests()
    {
        _sut = new AspNetCoreEventProcessor(Options.Create(_options));
    }

    [Fact]
    public void Process_ServerName_NotOverwritten()
    {
        var target = new SentryEvent();
        const string expectedServerName = "original";
        target.ServerName = expectedServerName;

        _ = _sut.Process(target);

        Assert.Equal(expectedServerName, target.ServerName);
    }

    [Fact]
    public void Process_ServerName_SetToEnvironmentMachineName()
    {
        var target = new SentryEvent();

        _ = _sut.Process(target);

        Assert.Equal(Environment.MachineName, target.ServerName);
    }

    [Fact]
    public void Process_HostNameFalse_ServerNameNotSet()
    {
        _options.ConfigureDataCollection(dataCollection => dataCollection.HostName = false);
        var target = new SentryEvent();

        _ = _sut.Process(target);

        Assert.Null(target.ServerName);
    }
}
