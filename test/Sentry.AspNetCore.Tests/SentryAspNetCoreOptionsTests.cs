namespace Sentry.AspNetCore.Tests;

public class SentryAspNetCoreOptionsTests
{
    [Fact]
    public void AttachServerNameFalse_LogsIncludeMachineName()
    {
        var options = new SentryAspNetCoreOptions { AttachServerName = false };
        options.ConfigureDataCollection();
        var log = new SentryLog(DateTimeOffset.UtcNow, SentryId.Create(), SentryLogLevel.Info, "message");

        log.SetDefaultAttributes(options, new Scope(options));

        Assert.True(log.TryGetAttribute("server.address", out var serverAddress));
        Assert.Equal(Environment.MachineName, serverAddress);
    }
}
