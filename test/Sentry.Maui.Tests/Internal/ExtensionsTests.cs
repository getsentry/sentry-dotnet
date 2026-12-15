using Sentry.Maui.Internal;

namespace Sentry.Maui.Tests.Internal;

public class ExtensionsTests
{
    [Fact]
    public void AddElementInfo_EntryWithIncludeText_OmitsText()
    {
        // Arrange
        var options = new SentryMauiOptions { IncludeTextInBreadcrumbs = true };
        var entry = new Entry { Text = "hunter2" };
        var data = new Dictionary<string, string>();

        // Act
        data.AddElementInfo(options, entry, null);

        // Assert
        Assert.DoesNotContain("hunter2", data.Values);
    }

    [Fact]
    public void AddElementInfo_CustomTextInputWithIncludeText_OmitsText()
    {
        // Arrange
        var options = new SentryMauiOptions { IncludeTextInBreadcrumbs = true };
        var input = Substitute.For<View, ITextInput>();
        ((IText)input).Text.Returns("hunter2");
        var data = new Dictionary<string, string>();

        // Act
        data.AddElementInfo(options, input, null);

        // Assert
        Assert.DoesNotContain("hunter2", data.Values);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AddElementInfo_Label_IncludesTextOnlyWithIncludeText(bool includeText)
    {
        // Arrange
        var options = new SentryMauiOptions { IncludeTextInBreadcrumbs = includeText };
        var label = new Label { Text = "Welcome back" };
        var data = new Dictionary<string, string>();

        // Act
        data.AddElementInfo(options, label, null);

        // Assert
        Assert.Equal(includeText ? "Welcome back" : null, data.GetValueOrDefault($"{nameof(Label)}.{nameof(Label.Text)}"));
    }
}
