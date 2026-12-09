#if !NETFRAMEWORK
using Microsoft.Extensions.Configuration;

namespace Sentry.Tests;

public class BindableSentryOptionsTests : BindableTests<SentryOptions>
{
    [Fact]
    public void BindableProperties_MatchOptionsProperties()
    {
        var actual = GetPropertyNames<BindableSentryOptions>();
        AssertPropertiesMatchOptions(actual);
    }

    [Fact]
    public void ApplyTo_SetsOptionsFromConfig()
    {
        // Arrange
        var actual = new SentryOptions();
        var bindable = new BindableSentryOptions();

        // Act
        Fixture.Config.Bind(bindable);
        bindable.ApplyTo(actual);

        // Assert
        AssertContainsExpectedPropertyValues(actual);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ApplyTo_AttachServerNameConfigured_OverridesDefault(bool configured)
    {
        // Arrange
        var actual = new SentryOptions();
        var bindable = new BindableSentryOptions();
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string>
            {
                ["AttachServerName"] = configured.ToString()
            })
            .Build();

        // Act
        config.Bind(bindable);
        bindable.ApplyTo(actual);

        // Assert
        actual.AttachServerName.Should().Be(configured);
    }

    [Fact]
    public void ApplyTo_TraceIgnoreStatusCodesNotConfigured_KeepsDefault()
    {
        // Arrange
        var actual = new SentryOptions();
        var bindable = new BindableSentryOptions();

        // Act
        new ConfigurationBuilder().Build().Bind(bindable);
        bindable.ApplyTo(actual);

        // Assert
        actual.TraceIgnoreStatusCodes.Should().Equal(new SentryOptions().TraceIgnoreStatusCodes);
    }

    [Fact]
    public void ApplyTo_TraceIgnoreStatusCodesConfigured_ReplacesDefault()
    {
        // Arrange
        var actual = new SentryOptions();
        var bindable = new BindableSentryOptions();
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string>
            {
                ["TraceIgnoreStatusCodes:0"] = "404",
                ["TraceIgnoreStatusCodes:1"] = "305-399"
            })
            .Build();

        // Act
        config.Bind(bindable);
        bindable.ApplyTo(actual);

        // Assert
        actual.TraceIgnoreStatusCodes.Should().Equal(404, (305, 399));
    }

    [Fact]
    public void ApplyTo_FailedRequestStatusCodesNotConfigured_KeepsDefault()
    {
        // Arrange
        var actual = new SentryOptions();
        var bindable = new BindableSentryOptions();

        // Act
        new ConfigurationBuilder().Build().Bind(bindable);
        bindable.ApplyTo(actual);

        // Assert
        actual.FailedRequestStatusCodes.Should().Equal(new SentryOptions().FailedRequestStatusCodes);
    }

    [Fact]
    public void ApplyTo_FailedRequestStatusCodesConfigured_ReplacesDefault()
    {
        // Arrange
        var actual = new SentryOptions();
        var bindable = new BindableSentryOptions();
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string>
            {
                ["FailedRequestStatusCodes:0"] = "404",
                ["FailedRequestStatusCodes:1"] = "500-599"
            })
            .Build();

        // Act
        config.Bind(bindable);
        bindable.ApplyTo(actual);

        // Assert
        actual.FailedRequestStatusCodes.Should().Equal(404, (500, 599));
    }

    [Theory]
    [InlineData("")]
    public void ApplyTo_EmptyStatusCodeConfigured_SkipsEntry(string value)
    {
        // Arrange
        var actual = new SentryOptions();
        var bindable = new BindableSentryOptions();
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string>
            {
                ["TraceIgnoreStatusCodes:0"] = "404",
                ["TraceIgnoreStatusCodes:1"] = value
            })
            .Build();

        // Act
        config.Bind(bindable);
        bindable.ApplyTo(actual);

        // Assert
        actual.TraceIgnoreStatusCodes.Should().Equal(new HttpStatusCodeRange(404));
    }

    [Fact]
    public void ApplyTo_InvalidStatusCodeConfigured_ThrowsNamingTheOption()
    {
        // Arrange
        var bindable = new BindableSentryOptions { FailedRequestStatusCodes = ["5xx"] };

        // Act
        var act = () => bindable.ApplyTo(new SentryOptions());

        // Assert
        act.Should().Throw<FormatException>().WithMessage("*'5xx'*FailedRequestStatusCodes*");
    }
}
#endif
