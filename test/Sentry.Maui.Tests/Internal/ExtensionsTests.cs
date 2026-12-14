using Sentry.Maui.Internal;

namespace Sentry.Maui.Tests.Internal;

public class ExtensionsTests
{
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void AddElementInfo_EntryWithIncludeText_OmitsPasswordText(bool isPassword, bool expectText)
    {
        // Arrange
        var options = new SentryMauiOptions { IncludeTextInBreadcrumbs = true };
        var entry = new Entry { Text = "hunter2", IsPassword = isPassword };
        var data = new Dictionary<string, string>();

        // Act
        data.AddElementInfo(options, entry, null);

        // Assert
        Assert.Equal(expectText, data.ContainsKey($"{nameof(Entry)}.{nameof(Entry.Text)}"));
    }
}
