namespace Sentry.AspNetCore.Tests;

public class SentryAspNetCoreOptionsTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("my-server")]
    public void AttachServerNameFalse_LogsIncludeServerName(string serverName)
    {
        var options = new SentryAspNetCoreOptions { ServerName = serverName, AttachServerName = false };
        options.ConfigureDataCollection();
        var log = new SentryLog(DateTimeOffset.UtcNow, SentryId.Create(), SentryLogLevel.Info, "message");

        log.SetDefaultAttributes(options, new Scope(options));

        Assert.True(log.TryGetAttribute("server.address", out var serverAddress));
        Assert.Equal(serverName ?? Environment.MachineName, serverAddress);
    }
}
