using Sentry.Maui.Internal;
using Device = Sentry.Protocol.Device;

namespace Sentry.Maui.Tests.Internal;

public partial class MauiDeviceDataTests
{
    [Fact]
    public void ApplyMauiDeviceData_DeviceHasName_NameNotSet()
    {
        // Arrange
        var deviceInfo = Substitute.For<IDeviceInfo>();
        deviceInfo.Platform.Returns(DevicePlatform.Android);
        deviceInfo.Name.Returns("Jane's Pixel");
        deviceInfo.Model.Returns("Pixel 9");
        var device = new Device();

        // Act
        device.ApplyMauiDeviceData(deviceInfo, null, null);

        // Assert
        device.Model.Should().Be("Pixel 9");
        device.Name.Should().BeNull();
    }
}
