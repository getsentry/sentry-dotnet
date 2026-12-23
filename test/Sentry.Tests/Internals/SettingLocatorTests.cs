using Sentry.Http;
using Sentry.Tests.Helpers.Reflection;

namespace Sentry.Tests.Internals;

public class SettingLocatorTests
{
    private const string DisableSdkDsnValue = SentryConstants.DisableSdkDsnValue;
    private const string DsnEnvironmentVariable = Constants.DsnEnvironmentVariable;
    private const string EnvironmentEnvironmentVariable = Constants.EnvironmentEnvironmentVariable;
    private const string ReleaseEnvironmentVariable = Constants.ReleaseEnvironmentVariable;
    private const string SpotlightEnvironmentVariable = Constants.SpotlightEnvironmentVariable;

    private static Assembly GetAssemblyWithDsn(string dsn) =>
        AssemblyCreationHelper.CreateAssemblyWithDsnAttribute(dsn);

    [Fact]
    public void SetOnOptionsByDefault()
    {
        var options = new SentryOptions();
        var locator = options.SettingLocator;

        Assert.IsType<SettingLocator>(locator);
    }

    [Fact]
    public void UsesRealEnvironmentVariablesByDefault()
    {
        var tempVarName = Guid.NewGuid().ToString();
        Environment.SetEnvironmentVariable(tempVarName, "1");

        var options = new SentryOptions();
        var result = options.SettingLocator.GetEnvironmentVariable(tempVarName);

        Assert.Equal("1", result);
    }

    [Fact]
    public void CanUseFakeEnvironmentVariables()
    {
        var tempVarName = Guid.NewGuid().ToString();

        var options = new SentryOptions();
        options.FakeSettings().EnvironmentVariables[tempVarName] = "1";

        var result = options.SettingLocator.GetEnvironmentVariable(tempVarName);

        Assert.Equal("1", result);
    }

    [Fact]
    public void FakeEnvironmentVariableDoesntSetRealVariable()
    {
        var tempVarName = Guid.NewGuid().ToString();

        var options = new SentryOptions();
        options.FakeSettings().EnvironmentVariables[tempVarName] = "1";

        var result = Environment.GetEnvironmentVariable(tempVarName);

        Assert.Null(result);
    }

    [Fact]
    public void UsesEntryAssemblyByDefault()
    {
        var expected = Assembly.GetEntryAssembly();
        var options = new SentryOptions();

        var actual = options.SettingLocator.AssemblyForAttributes;

        Assert.Same(expected, actual);
    }

    [Fact]
    public void CanUseOtherAssembly()
    {
        var expected = typeof(object).Assembly;
        var options = new SentryOptions();
        options.FakeSettings().AssemblyForAttributes = expected;

        var actual = options.SettingLocator.AssemblyForAttributes;

        Assert.Same(expected, actual);
    }

    [SkippableFact]
    public void GetDsn_WithEmptyString_DoesNotThrow()
    {
#if SENTRY_DSN_DEFINED_IN_ENV
        Skip.If(true, "This test only works when the DSN is not configured as an environment variable.");
#endif
        var options = new SentryOptions { Dsn = DisableSdkDsnValue };

        var dsn = options.SettingLocator.GetDsn();

        Assert.Equal(DisableSdkDsnValue, dsn);
        Assert.Equal(DisableSdkDsnValue, options.Dsn);
    }

    [Fact]
    public void GetDsn_WithDsnInEnvironmentVariable_ReturnsAndSetsDsn()
    {
        var options = new SentryOptions();
        options.FakeSettings().EnvironmentVariables[DsnEnvironmentVariable] = ValidDsn;

        var dsn = options.SettingLocator.GetDsn();

        Assert.Equal(ValidDsn, dsn);
        Assert.Equal(ValidDsn, options.Dsn);
    }

    [Fact]
    public void GetDsn_WithDsnInAttribute_ReturnsAndSetsDsn()
    {
        var options = new SentryOptions();
        options.FakeSettings().AssemblyForAttributes = GetAssemblyWithDsn(ValidDsn);

        var dsn = options.SettingLocator.GetDsn();

        Assert.Equal(ValidDsn, dsn);
        Assert.Equal(ValidDsn, options.Dsn);
    }

    [Fact]
    public void GetDsn_WithDsnInBothEnvironmentVariableAndAttribute_ReturnsAndSetsDsnFromEnvironmentVariable()
    {
        const string validDsn1 = ValidDsn + "1";
        const string validDsn2 = ValidDsn + "2";

        var options = new SentryOptions();
        options.FakeSettings().EnvironmentVariables[DsnEnvironmentVariable] = validDsn1;
        options.FakeSettings().AssemblyForAttributes = GetAssemblyWithDsn(validDsn2);

        var dsn = options.SettingLocator.GetDsn();

        Assert.Equal(validDsn1, dsn);
        Assert.Equal(validDsn1, options.Dsn);
    }

    [Fact]
    public void GetDsn_DsnIsNonEmptyString_IgnoresEnvironmentVariable()
    {
        const string validDsn1 = ValidDsn + "1";
        const string validDsn2 = ValidDsn + "2";

        var options = new SentryOptions { Dsn = validDsn1 };
        options.FakeSettings().EnvironmentVariables[DsnEnvironmentVariable] = validDsn2;

        var dsn = options.SettingLocator.GetDsn();

        Assert.Equal(validDsn1, dsn);
        Assert.Equal(validDsn1, options.Dsn);
    }

    [Fact]
    public void GetDsn_DsnIsNonEmptyString_IgnoresAttribute()
    {
        const string validDsn1 = ValidDsn + "1";
        const string validDsn2 = ValidDsn + "2";

        var options = new SentryOptions { Dsn = validDsn1 };
        options.FakeSettings().AssemblyForAttributes = GetAssemblyWithDsn(validDsn2);

        var dsn = options.SettingLocator.GetDsn();

        Assert.Equal(validDsn1, dsn);
        Assert.Equal(validDsn1, options.Dsn);
    }

    [SkippableFact]
    public void GetDsn_WithNoValueAnywhere_ThrowsException()
    {
#if SENTRY_DSN_DEFINED_IN_ENV
        Skip.If(true, "This test only works when the DSN is not configured as an environment variable.");
#endif
        var options = new SentryOptions();

        Assert.Throws<ArgumentNullException>(() => options.SettingLocator.GetDsn());
    }

    [Fact]
    public void GetDsn_WithDisabledDsnInEnvironmentVariable_ReturnsAndSetsDisabledDsn()
    {
        var options = new SentryOptions();
        options.FakeSettings().EnvironmentVariables[DsnEnvironmentVariable] = DisableSdkDsnValue;

        var dsn = options.SettingLocator.GetDsn();

        Assert.Equal(DisableSdkDsnValue, dsn);
        Assert.Equal(DisableSdkDsnValue, options.Dsn);
    }

    [Fact]
    public void GetDsn_WithDisabledDsnInAttribute_ReturnsAndSetsDisabledDsn()
    {
        var options = new SentryOptions();
        options.FakeSettings().AssemblyForAttributes = GetAssemblyWithDsn(DisableSdkDsnValue);

        var dsn = options.SettingLocator.GetDsn();

        Assert.Equal(DisableSdkDsnValue, dsn);
        Assert.Equal(DisableSdkDsnValue, options.Dsn);
    }

    [Fact]
    public void GetDsn_WithDisabledDsnInEnvironmentVariableButValidDsnInAttribute_ReturnsAndSetsDisabledDsn()
    {
        var options = new SentryOptions();
        options.FakeSettings().EnvironmentVariables[DsnEnvironmentVariable] = DisableSdkDsnValue;
        options.FakeSettings().AssemblyForAttributes = GetAssemblyWithDsn(ValidDsn);

        var dsn = options.SettingLocator.GetDsn();

        Assert.Equal(DisableSdkDsnValue, dsn);
        Assert.Equal(DisableSdkDsnValue, options.Dsn);
    }

    [Fact]
    public void GetDsn_DsnIsStringEmptyButEnvironmentValid_ReturnsAndSetsEnvironmentDsn()
    {
        var options = new SentryOptions { Dsn = string.Empty };
        options.FakeSettings().EnvironmentVariables[DsnEnvironmentVariable] = ValidDsn;

        var dsn = options.SettingLocator.GetDsn();

        Assert.Equal(ValidDsn, dsn);
        Assert.Equal(ValidDsn, options.Dsn);
    }

    [Fact]
    public void GetDsn_DsnIsStringEmptyButAttributeValid_ReturnsAndSetsAttributeDsn()
    {
        var options = new SentryOptions { Dsn = string.Empty };
        options.FakeSettings().AssemblyForAttributes = GetAssemblyWithDsn(ValidDsn);

        var dsn = options.SettingLocator.GetDsn();

        Assert.Equal(ValidDsn, dsn);
        Assert.Equal(ValidDsn, options.Dsn);
    }

    [Fact]
    public void GetDsn_DsnIsStringEmptyButEnvironmentAndAttributeValid_ReturnsAndSetsEnvironmentDsn()
    {
        const string validDsn1 = ValidDsn + "1";
        const string validDsn2 = ValidDsn + "2";

        var options = new SentryOptions { Dsn = string.Empty };
        options.FakeSettings().EnvironmentVariables[DsnEnvironmentVariable] = validDsn1;
        options.FakeSettings().AssemblyForAttributes = GetAssemblyWithDsn(validDsn2);

        var dsn = options.SettingLocator.GetDsn();

        Assert.Equal(validDsn1, dsn);
        Assert.Equal(validDsn1, options.Dsn);
    }

    [Fact]
    public void GetEnvironment_WithEnvironmentInEnvironmentVariable_ReturnsAndSetsEnvironment()
    {
        var options = new SentryOptions();
        options.FakeSettings().EnvironmentVariables[EnvironmentEnvironmentVariable] = "Foo";

        var environment = options.SettingLocator.GetEnvironment();

        Assert.Equal("Foo", environment);
        Assert.Equal("Foo", options.Environment);
    }

    [Fact]
    public void GetEnvironment_WithOptionAlreadySet_IgnoresEnvironmentVariable()
    {
        var options = new SentryOptions { Environment = "Foo" };
        options.FakeSettings().EnvironmentVariables[EnvironmentEnvironmentVariable] = "Bar";

        var environment = options.SettingLocator.GetEnvironment();

        Assert.Equal("Foo", environment);
        Assert.Equal("Foo", options.Environment);
    }

    [Fact]
    public void GetEnvironment_WithNoValueAnywhere_ReturnsAndSetsDefault()
    {
        var options = new SentryOptions();

        var environment = options.SettingLocator.GetEnvironment();

        var expected = Debugger.IsAttached
            ? Internal.Constants.DebugEnvironmentSetting
            : Internal.Constants.ProductionEnvironmentSetting;

        Assert.Equal(expected, environment);
        Assert.Equal(expected, options.Environment);
    }

    [Fact]
    public void GetEnvironment_CanOptOutOfDefault()
    {
        var options = new SentryOptions();

        var environment = options.SettingLocator.GetEnvironment(useDefaultIfNotFound: false);

        Assert.Null(environment);
        Assert.Null(options.Environment);
    }

    [Fact]
    public void GetRelease_WithEnvironmentVariable_ReturnsAndSetsRelease()
    {
        var options = new SentryOptions();
        options.FakeSettings().EnvironmentVariables[ReleaseEnvironmentVariable] = "1.2.3";

        var release = options.SettingLocator.GetRelease();

        Assert.Equal("1.2.3", release);
        Assert.Equal("1.2.3", options.Release);
    }

    [Fact]
    public void GetRelease_WithOptionAlreadySet_IgnoresEnvironmentVariable()
    {
        var options = new SentryOptions { Release = "1.2.3" };
        options.FakeSettings().EnvironmentVariables[ReleaseEnvironmentVariable] = "4.5.6";

        var release = options.SettingLocator.GetRelease();

        Assert.Equal("1.2.3", release);
        Assert.Equal("1.2.3", options.Release);
    }

    [Fact]
    public void GetRelease_WithNoValueAnywhere_ReturnsAndSetsDefault()
    {
        var assembly = typeof(SentrySdk).Assembly;
        var options = new SentryOptions();
        options.FakeSettings().AssemblyForAttributes = assembly;

        var release = options.SettingLocator.GetRelease();

        var expected = ApplicationVersionLocator.GetCurrent(assembly);

        Assert.Equal(expected, release);
        Assert.Equal(expected, options.Release);
    }

    [Fact]
    public void TryGetDsn_WithNoValueAnywhere_ReturnsNull()
    {
        var options = new SentryOptions();
        options.FakeSettings().AssemblyForAttributes = AssemblyCreationHelper.CreateAssembly();

        Assert.Null(options.SettingLocator.TryGetDsn());
    }

    [Fact]
    public void TryGetDsn_WithDsnInEnvironmentVariable_ReturnsDsnWithoutSettingIt()
    {
        var options = new SentryOptions();
        options.FakeSettings().EnvironmentVariables[DsnEnvironmentVariable] = ValidDsn;

        Assert.Equal(ValidDsn, options.SettingLocator.TryGetDsn());
        Assert.Null(options.Dsn);
    }

    [Fact]
    public void TryGetDsn_WithDsnInAttribute_ReturnsDsn()
    {
        var options = new SentryOptions();
        options.FakeSettings().AssemblyForAttributes = GetAssemblyWithDsn(ValidDsn);

        Assert.Equal(ValidDsn, options.SettingLocator.TryGetDsn());
    }

    [Fact]
    public void TryGetDsn_WithDisabledDsnInEnvironmentVariableButValidDsnInAttribute_ReturnsNull()
    {
        var options = new SentryOptions();
        options.FakeSettings().EnvironmentVariables[DsnEnvironmentVariable] = DisableSdkDsnValue;
        options.FakeSettings().AssemblyForAttributes = GetAssemblyWithDsn(ValidDsn);

        Assert.Null(options.SettingLocator.TryGetDsn());
    }

    [Fact]
    public void TryGetDsn_WithDisabledDsnInOptions_ReturnsNull()
    {
        var options = new SentryOptions { Dsn = DisableSdkDsnValue };
        options.FakeSettings().EnvironmentVariables[DsnEnvironmentVariable] = ValidDsn;

        Assert.Null(options.SettingLocator.TryGetDsn());
    }

    [Theory]
    [InlineData(null, false, "http://localhost:8969/stream")]
    [InlineData("", false, "http://localhost:8969/stream")]
    [InlineData("true", true, "http://localhost:8969/stream")]
    [InlineData("t", true, "http://localhost:8969/stream")]
    [InlineData("y", true, "http://localhost:8969/stream")]
    [InlineData("yes", true, "http://localhost:8969/stream")]
    [InlineData("on", true, "http://localhost:8969/stream")]
    [InlineData("1", true, "http://localhost:8969/stream")]
    [InlineData(" TRUE ", true, "http://localhost:8969/stream")]
    [InlineData("false", false, "http://localhost:8969/stream")]
    [InlineData("f", false, "http://localhost:8969/stream")]
    [InlineData("n", false, "http://localhost:8969/stream")]
    [InlineData("no", false, "http://localhost:8969/stream")]
    [InlineData("off", false, "http://localhost:8969/stream")]
    [InlineData("0", false, "http://localhost:8969/stream")]
    [InlineData("http://localhost:1234/stream/a/b", true, "http://localhost:1234/stream/a/b")]
    [InlineData("https://example.com/stream", true, "https://example.com/stream")]
    [InlineData("/stream", false, "http://localhost:8969/stream")]
    [InlineData("ftp://localhost", false, "http://localhost:8969/stream")]
    [InlineData("maybe", false, "http://localhost:8969/stream")]
    public void ResolveSpotlight_NotConfigured_UsesEnvironmentVariable(string value, bool enabled, string url)
    {
        var options = new SentryOptions();
        options.FakeSettings().EnvironmentVariables[SpotlightEnvironmentVariable] = value;

        options.SettingLocator.ResolveSpotlight();

        Assert.Equal(enabled, options.EnableSpotlight);
        Assert.Equal(url, options.SpotlightUrl);
    }

    [Theory]
    [InlineData("http://localhost:1234/stream", true, null, true, "http://localhost:1234/stream")]
    [InlineData("http://localhost:1234/stream", true, "http://localhost:5678/stream", true, "http://localhost:5678/stream")]
    [InlineData("http://localhost:1234/stream", null, "http://localhost:5678/stream", true, "http://localhost:5678/stream")]
    [InlineData("http://localhost:1234/stream", false, null, false, "http://localhost:1234/stream")]
    [InlineData("true", false, null, false, "http://localhost:8969/stream")]
    [InlineData("false", true, null, true, "http://localhost:8969/stream")]
    public void ResolveSpotlight_Configured_OptionsWin(string value, bool? enableOption, string urlOption, bool enabled, string url)
    {
        var options = new SentryOptions();
        options.FakeSettings().EnvironmentVariables[SpotlightEnvironmentVariable] = value;
        new BindableSentryOptions { EnableSpotlight = enableOption, SpotlightUrl = urlOption }.ApplyTo(options);

        options.SettingLocator.ResolveSpotlight();

        Assert.Equal(enabled, options.EnableSpotlight);
        Assert.Equal(url, options.SpotlightUrl);
    }

    [Fact]
    public void ResolveSpotlight_OptionsSetInCodeAndNotInConfiguration_KeepsOptions()
    {
        var options = new SentryOptions { EnableSpotlight = true, SpotlightUrl = "http://localhost:5678/stream" };
        options.FakeSettings().EnvironmentVariables[SpotlightEnvironmentVariable] = "http://localhost:1234/stream";
        new BindableSentryOptions().ApplyTo(options);

        options.SettingLocator.ResolveSpotlight();

        Assert.True(options.EnableSpotlight);
        Assert.Equal("http://localhost:5678/stream", options.SpotlightUrl);
    }

    [Theory]
    [InlineData("false")]
    [InlineData("f")]
    [InlineData("n")]
    [InlineData("no")]
    [InlineData("off")]
    [InlineData("0")]
    public void ResolveSpotlight_FalseValue_LogsNoWarning(string value)
    {
        var logger = new InMemoryDiagnosticLogger();
        var options = new SentryOptions { Debug = true, DiagnosticLogger = logger };
        options.FakeSettings().EnvironmentVariables[SpotlightEnvironmentVariable] = value;

        options.SettingLocator.ResolveSpotlight();

        Assert.DoesNotContain(logger.Entries, entry => entry.Level == SentryLevel.Warning);
    }

    [Fact]
    public void ResolveSpotlight_InvalidValue_LogsWarning()
    {
        var logger = new InMemoryDiagnosticLogger();
        var options = new SentryOptions { Debug = true, DiagnosticLogger = logger };
        options.FakeSettings().EnvironmentVariables[SpotlightEnvironmentVariable] = "maybe";

        options.SettingLocator.ResolveSpotlight();

        Assert.Contains(logger.Entries, entry => entry.Level == SentryLevel.Warning && entry.Args.Contains("maybe"));
    }

    [Fact]
    public void ResolveSpotlight_EnvironmentVariableSet_SdkComposerCreatesSpotlightTransport()
    {
        var options = new SentryOptions { Dsn = ValidDsn };
        options.FakeSettings().EnvironmentVariables[SpotlightEnvironmentVariable] = "true";

        using var worker = (IDisposable)new SdkComposer(options, null).CreateBackgroundWorker();

        Assert.IsType<SpotlightHttpTransport>(options.Transport);
    }
}
