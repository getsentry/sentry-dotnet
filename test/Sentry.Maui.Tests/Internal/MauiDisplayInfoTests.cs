#if !ANDROID
using Sentry.Maui.Internal;
using Device = Sentry.Protocol.Device;

namespace Sentry.Maui.Tests.Internal;

public class MauiDisplayInfoTests
{
    [Theory]
    [InlineData(DisplayOrientation.Portrait, DeviceOrientation.Portrait)]
    [InlineData(DisplayOrientation.Landscape, DeviceOrientation.Landscape)]
    [InlineData(DisplayOrientation.Unknown, null)]
    public void ApplyDisplayInfo_EmptyDevice_AppliesDisplayInfo(DisplayOrientation orientation, DeviceOrientation? expected)
    {
        // Arrange
        var device = new Device();
        var display = new DisplayInfo(1179.9, 2556.2, 3, orientation, DisplayRotation.Rotation0);

        // Act
        device.ApplyDisplayInfo(display);

        // Assert
        device.ScreenResolution.Should().Be("1179x2556");
        device.ScreenDensity.Should().Be(3);
        device.Orientation.Should().Be(expected);
    }

    [Fact]
    public void ApplyDisplayInfo_ExistingDisplayInfo_KeepsExistingDisplayInfo()
    {
        // Arrange
        var device = new Device
        {
            ScreenResolution = "1x2",
            ScreenDensity = 4,
            Orientation = DeviceOrientation.Landscape
        };
        var display = new DisplayInfo(1179, 2556, 3, DisplayOrientation.Portrait, DisplayRotation.Rotation0);

        // Act
        device.ApplyDisplayInfo(display);

        // Assert
        device.ScreenResolution.Should().Be("1x2");
        device.ScreenDensity.Should().Be(4);
        device.Orientation.Should().Be(DeviceOrientation.Landscape);
    }
}
#endif
