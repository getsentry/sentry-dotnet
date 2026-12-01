using Sentry.Maui.Internal;

namespace Sentry.Maui.Tests.Internal;

public class MauiLogAttributesTests
{
    private static IDeviceInfo CreateDeviceInfo(DevicePlatform platform)
    {
        var deviceInfo = Substitute.For<IDeviceInfo>();
        deviceInfo.Platform.Returns(platform);
        deviceInfo.VersionString.Returns("15");
        deviceInfo.Model.Returns("Pixel 9");
        deviceInfo.Manufacturer.Returns("Google");
        return deviceInfo;
    }

    [Fact]
    public void Create_KnownPlatform_ReturnsDeviceAndOsAttributes()
    {
        var attributes = MauiLogAttributes.Create(CreateDeviceInfo(DevicePlatform.Android), null);

        attributes.Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["os.name"] = "Android",
            ["os.version"] = "15",
            ["device.brand"] = "Google",
            ["device.model"] = "Pixel 9",
        });
    }

    [Fact]
    public void Create_UnknownPlatform_ReturnsNone()
    {
        var attributes = MauiLogAttributes.Create(CreateDeviceInfo(DevicePlatform.Unknown), null);

        attributes.Should().BeEmpty();
    }

    [Fact]
    public void Create_DeviceInfoThrows_LogsAndReturnsNone()
    {
        var deviceInfo = Substitute.For<IDeviceInfo>();
        deviceInfo.Platform.Throws(new InvalidOperationException());
        var logger = new InMemoryDiagnosticLogger();

        var attributes = MauiLogAttributes.Create(deviceInfo, logger);

        attributes.Should().BeEmpty();
        logger.Entries.Should().Contain(e => e.Level == SentryLevel.Error);
    }
}
