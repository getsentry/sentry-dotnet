#pragma warning disable CS0618

using System.Text.Encodings.Web;
using Sentry.PlatformAbstractions;

namespace Sentry.Tests;

/// <summary>
/// See <see href="https://develop.sentry.dev/sdk/telemetry/logs/"/>.
/// See also <see cref="Sentry.Tests.Protocol.StructuredLogTests"/>.
/// </summary>
public class SentryLogTests
{
    private static readonly DateTimeOffset Timestamp = new(2025, 04, 22, 14, 51, 00, 789, TimeSpan.FromHours(2));
    private static readonly SentryId TraceId = SentryId.Create();
    private static readonly SpanId? SpanId = Sentry.SpanId.Create();

    private static readonly ISystemClock Clock = new MockClock(Timestamp);

    private readonly TestOutputDiagnosticLogger _output;

    public SentryLogTests(ITestOutputHelper output)
    {
        _output = new TestOutputDiagnosticLogger(output);
    }

    [Fact]
    public void Create_Default_HasMinimalSpecification()
    {
        var log = new SentryLog(Timestamp, TraceId, (SentryLogLevel)24, "message");

        log.Timestamp.Should().Be(Timestamp);
        log.TraceId.Should().Be(TraceId);
        log.Level.Should().Be((SentryLogLevel)24);
        log.Message.Should().Be("message");
        log.Template.Should().BeNull();
        log.Parameters.Should().BeEmpty();
        log.SpanId.Should().BeNull();
    }

    [Fact]
    public void Protocol_Default_VerifyAttributes()
    {
        var options = new SentryOptions
        {
            Environment = "my-environment",
            Release = "my-release",
        };
        var scope = new Scope(options);
        scope.Sdk.Name = "Sentry.Test.SDK";
        scope.Sdk.Version = "1.2.3-test+Sentry";

        var log = new SentryLog(Timestamp, TraceId, (SentryLogLevel)24, "message")
        {
            Template = "template",
            Parameters = ImmutableArray.Create(new KeyValuePair<string, object>("param", "params")),
            SpanId = SpanId,
        };
        log.SetAttribute("attribute", "value");
        log.SetDefaultAttributes(options, scope);

        log.Timestamp.Should().Be(Timestamp);
        log.TraceId.Should().Be(TraceId);
        log.Level.Should().Be((SentryLogLevel)24);
        log.Message.Should().Be("message");
        log.Template.Should().Be("template");
        log.Parameters.Should().BeEquivalentTo(new KeyValuePair<string, object>[] { new("param", "params"), });
        log.SpanId.Should().Be(SpanId);

        // should only show up in sdk integrations
        log.Attributes.ShouldNotContain<string>("sentry.origin");

        log.Attributes.ShouldContain<string>("attribute", "value");
        log.Attributes.ShouldContain<string>("sentry.environment", options.Environment);
        log.Attributes.ShouldContain<string>("sentry.release", options.Release);
        log.Attributes.ShouldContain<string>("sentry.sdk.name", scope.Sdk.Name);
        log.Attributes.ShouldContain<string>("sentry.sdk.version", scope.Sdk.Version);
        log.Attributes.ShouldNotContain<object>("not-found");
    }

    [Fact]
    public void SetDefaultAttributes_EmptyScopeSdk_UsesSdkInstance()
    {
        var options = new SentryOptions();
        var log = new SentryLog(Timestamp, TraceId, SentryLogLevel.Info, "message");

        // A console app does not populate scope.Sdk, so its Name and Version stay null.
        // The log must still carry the SDK name and version (see #5352).
        log.SetDefaultAttributes(options, new Scope(options));

        SdkVersion.Instance.Version.Should().NotBeNullOrWhiteSpace();
        log.Attributes.ShouldContain("sentry.sdk.name", Constants.SdkName);
        log.Attributes.ShouldContain("sentry.sdk.version", SdkVersion.Instance.Version);
    }

    [Fact]
    public void SetDefaultAttributes_ScopeSdkNameOnly_KeepsIntegrationName()
    {
        var options = new SentryOptions();
        var scope = new Scope(options);
        scope.Sdk.Name = "sentry.dotnet.serilog";

        var log = new SentryLog(Timestamp, TraceId, SentryLogLevel.Info, "message");

        // An integration sets the name but its version can be null. The fallback must not relabel it
        // with the default SDK name; only a fully unset SDK gets the default (see #5483).
        log.SetDefaultAttributes(options, scope);

        log.Attributes.ShouldContain("sentry.sdk.name", "sentry.dotnet.serilog");
        log.Attributes.ShouldNotContain<string>("sentry.sdk.version");
    }

    [Fact]
    public void SetDefaultAttributes_InitPathSetsSdk_UsesInitPathSdk()
    {
        var options = new SentryOptions();
        options.SetSdk("sentry.dotnet.test", new SdkVersion { Name = "Sentry.Test", Version = "1.2.3" });
        var log = new SentryLog(Timestamp, TraceId, SentryLogLevel.Info, "message");

        log.SetDefaultAttributes(options, new Scope(options));

        log.Attributes.ShouldContain("sentry.sdk.name", "sentry.dotnet.test");
        log.Attributes.ShouldContain("sentry.sdk.version", "1.2.3");
    }

    [Fact]
    public void SetDefaultAttributes_DeviceLogAttributes_SetsDeviceAttributes()
    {
        var options = new SentryOptions
        {
            DeviceLogAttributes = new(() =>
            [
                new("os.name", "Android"),
                new("device.model", "Pixel 9"),
            ])
        };
        var log = new SentryLog(Timestamp, TraceId, SentryLogLevel.Info, "message");

        log.SetDefaultAttributes(options, new Scope(options));

        log.Attributes.ShouldContain("os.name", "Android");
        log.Attributes.ShouldContain("device.model", "Pixel 9");
    }

    [Fact]
    public void SetDefaultAttributes_ScopeEnvironment_OverridesDefault()
    {
        var options = new SentryOptions { Environment = "default" };
        var log = new SentryLog(Timestamp, TraceId, SentryLogLevel.Info, "message");

        log.SetDefaultAttributes(options, new Scope(options) { Environment = "override" });

        log.Attributes.ShouldContain("sentry.environment", "override");
    }

    [Fact]
    public void SetDefaultAttributes_OptionsServerName_SetsServerAddress()
    {
        var options = new SentryOptions { ServerName = "my-server" };
        options.ConfigureDataCollection(dataCollection => dataCollection.HostName = false);
        var log = new SentryLog(Timestamp, TraceId, SentryLogLevel.Info, "message");

        log.SetDefaultAttributes(options, new Scope(options));

        log.Attributes.ShouldContain("server.address", "my-server");
    }

    [Fact]
    public void SetDefaultAttributes_SendDefaultPii_SetsServerAddressToMachineName()
    {
        var options = new SentryOptions { HostNameDefault = true, SendDefaultPii = true };
        var log = new SentryLog(Timestamp, TraceId, SentryLogLevel.Info, "message");

        log.SetDefaultAttributes(options, new Scope(options));

        log.Attributes.ShouldContain("server.address", Environment.MachineName);
    }

    [Fact]
    public void SetDefaultAttributes_HostNameFalse_OmitsServerAddress()
    {
        var options = new SentryOptions { SendDefaultPii = true };
        options.ConfigureDataCollection(dataCollection => dataCollection.HostName = false);
        var log = new SentryLog(Timestamp, TraceId, SentryLogLevel.Info, "message");

        log.SetDefaultAttributes(options, new Scope(options));

        log.Attributes.ShouldNotContain<string>("server.address");
    }

    [Fact]
    public void SetDefaultAttributes_NoServerNameNoPii_OmitsServerAddress()
    {
        var options = new SentryOptions();
        var log = new SentryLog(Timestamp, TraceId, SentryLogLevel.Info, "message");

        log.SetDefaultAttributes(options, new Scope(options));

        log.Attributes.ShouldNotContain<string>("server.address");
    }

    [Fact]
    public void SetDefaultAttributes_ScopeUser_SetsUserAttributes()
    {
        var options = new SentryOptions();
        var scope = new Scope(options)
        {
            User = new SentryUser { Id = "user-id", Username = "user-name", Email = "user@example.com" },
        };
        var log = new SentryLog(Timestamp, TraceId, SentryLogLevel.Info, "message");

        log.SetDefaultAttributes(options, scope);

        log.Attributes.ShouldContain("user.id", "user-id");
        log.Attributes.ShouldContain("user.name", "user-name");
        log.Attributes.ShouldContain("user.email", "user@example.com");
    }

    [Fact]
    public void SetDefaultAttributes_NoScopeUser_OmitsUserAttributes()
    {
        var options = new SentryOptions();
        var log = new SentryLog(Timestamp, TraceId, SentryLogLevel.Info, "message");

        log.SetDefaultAttributes(options, new Scope(options));

        log.Attributes.ShouldNotContain<string>("user.id");
        log.Attributes.ShouldNotContain<string>("user.name");
        log.Attributes.ShouldNotContain<string>("user.email");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WriteTo_NoParameters_NoTemplate(bool hasParameters)
    {
        // Arrange
        ImmutableArray<KeyValuePair<string, object>> parameters = hasParameters
            ? [new KeyValuePair<string, object>("param", "params")]
            : [];
        var log = new SentryLog(Timestamp, TraceId, SentryLogLevel.Debug, "message")
        {
            Template = "template",
            Parameters = parameters,
            SpanId = SpanId,
        };

        // Act
        var document = log.ToJsonDocument(static (obj, writer, logger) => obj.WriteTo(writer, logger), _output);
        var attributes = document.RootElement.GetProperty("attributes");

        // Assert
        attributes.TryGetProperty("sentry.message.template", out _).Should().Be(hasParameters);
    }

    [Fact]
    public void WriteTo_Envelope_MinimalSerializedSentryLog()
    {
        var options = new SentryOptions
        {
            Environment = "my-environment",
            Release = "my-release",
        };

        var log = new SentryLog(Timestamp, TraceId, SentryLogLevel.Trace, "message");
        log.SetDefaultAttributes(options, new Scope(options));

        var envelope = Envelope.FromLog(new StructuredLog([log]));

        using var stream = new MemoryStream();
        envelope.Serialize(stream, _output, Clock);
        stream.Seek(0, SeekOrigin.Begin);
        using var reader = new StreamReader(stream);
        var header = JsonDocument.Parse(reader.ReadLine()!);
        var item = JsonDocument.Parse(reader.ReadLine()!);
        var payload = JsonDocument.Parse(reader.ReadLine()!);

        reader.EndOfStream.Should().BeTrue();

        header.ToIndentedJsonString().Should().Be($$"""
        {
          "sdk": {
            "name": "{{SdkVersion.Instance.Name}}",
            "version": "{{SdkVersion.Instance.Version}}"
          },
          "sent_at": "{{Timestamp.Format()}}"
        }
        """);

        item.ToIndentedJsonString().Should().Match("""
        {
          "type": "log",
          "item_count": 1,
          "content_type": "application/vnd.sentry.items.log+json",
          "length": ?*
        }
        """);

        payload.ToIndentedJsonString().Should().Be($$"""
        {
          "items": [
            {
              "timestamp": {{Timestamp.GetTimestamp()}},
              "level": "trace",
              "body": "message",
              "trace_id": "{{TraceId.ToString()}}",
              "attributes": {
                "sentry.environment": {
                  "value": "my-environment",
                  "type": "string"
                },
                "sentry.release": {
                  "value": "my-release",
                  "type": "string"
                },
                "sentry.sdk.name": {
                  "value": "{{SdkVersion.Instance.Name}}",
                  "type": "string"
                },
                "sentry.sdk.version": {
                  "value": "{{SdkVersion.Instance.Version}}",
                  "type": "string"
                }
              }
            }
          ]
        }
        """);

        _output.Entries.Should().BeEmpty();
    }

    [Fact]
    public void WriteTo_EnvelopeItem_MaximalSerializedSentryLog()
    {
        var options = new SentryOptions
        {
            Environment = "my-environment",
            Release = "my-release",
        };

        var log = new SentryLog(Timestamp, TraceId, (SentryLogLevel)24, "message")
        {
            Template = "template",
            Parameters = ImmutableArray.Create(new KeyValuePair<string, object>("0", "string"), new KeyValuePair<string, object>("1", false), new KeyValuePair<string, object>("2", 1), new KeyValuePair<string, object>("3", 2.2)),
            SpanId = SpanId,
        };
        log.SetAttribute("string-attribute", "string-value");
        log.SetAttribute("boolean-attribute", true);
        log.SetAttribute("integer-attribute", 3);
        log.SetAttribute("double-attribute", 4.4);
        var scope = new Scope(options);
        scope.Sdk.Name = "Sentry.Test.SDK";
        scope.Sdk.Version = "1.2.3-test+Sentry";
        log.SetDefaultAttributes(options, scope);

        var envelope = EnvelopeItem.FromLog(new StructuredLog([log]));

        using var stream = new MemoryStream();
        envelope.Serialize(stream, _output);
        stream.Seek(0, SeekOrigin.Begin);
        using var reader = new StreamReader(stream);
        var item = JsonDocument.Parse(reader.ReadLine()!);
        var payload = JsonDocument.Parse(reader.ReadLine()!);

        reader.EndOfStream.Should().BeTrue();

        item.ToIndentedJsonString().Should().Match("""
        {
          "type": "log",
          "item_count": 1,
          "content_type": "application/vnd.sentry.items.log+json",
          "length": ?*
        }
        """);

        payload.ToIndentedJsonString().Should().Be($$"""
        {
          "items": [
            {
              "timestamp": {{Timestamp.GetTimestamp()}},
              "level": "fatal",
              "body": "message",
              "trace_id": "{{TraceId.ToString()}}",
              "span_id": "{{SpanId.ToString()}}",
              "severity_number": 24,
              "attributes": {
                "sentry.message.template": {
                  "value": "template",
                  "type": "string"
                },
                "sentry.message.parameter.0": {
                  "value": "string",
                  "type": "string"
                },
                "sentry.message.parameter.1": {
                  "value": false,
                  "type": "boolean"
                },
                "sentry.message.parameter.2": {
                  "value": 1,
                  "type": "integer"
                },
                "sentry.message.parameter.3": {
                  "value": {{2.2.Format()}},
                  "type": "double"
                },
                "string-attribute": {
                  "value": "string-value",
                  "type": "string"
                },
                "boolean-attribute": {
                  "value": true,
                  "type": "boolean"
                },
                "integer-attribute": {
                  "value": 3,
                  "type": "integer"
                },
                "double-attribute": {
                  "value": {{4.4.Format()}},
                  "type": "double"
                },
                "sentry.environment": {
                  "value": "my-environment",
                  "type": "string"
                },
                "sentry.release": {
                  "value": "my-release",
                  "type": "string"
                },
                "sentry.sdk.name": {
                  "value": "Sentry.Test.SDK",
                  "type": "string"
                },
                "sentry.sdk.version": {
                  "value": "1.2.3-test+Sentry",
                  "type": "string"
                }
              }
            }
          ]
        }
        """);

        _output.Entries.Should().BeEmpty();
    }

    [Fact]
    public void WriteTo_MessageParameters_AsPrefixedAttributes()
    {
        var log = new SentryLog(Timestamp, TraceId, SentryLogLevel.Trace, "message")
        {
            Parameters =
            [
                new KeyValuePair<string, object>("0", 1),
                new KeyValuePair<string, object>("1", 2m),
                new KeyValuePair<string, object>("2", null),
            ],
        };

        var document = log.ToJsonDocument(static (obj, writer, logger) => obj.WriteTo(writer, logger), _output);

        var attributes = document.RootElement.GetProperty("attributes");
        attributes.EnumerateObject().Select(property => property.Name).Should().Equal("sentry.message.parameter.0", "sentry.message.parameter.1");
        attributes.GetProperty("sentry.message.parameter.0").GetRawText().Should().Be("""{"value":1,"type":"integer"}""");
        attributes.GetProperty("sentry.message.parameter.1").GetRawText().Should().Be("""{"value":"2","type":"string"}""");
        Assert.Collection(_output.Entries,
            entry => entry.Message.Should().Match("*decimal*is not supported*"),
            entry => entry.Message.Should().Match("*null*is not supported*ignored*"));
    }

    [Fact]
    public void WriteTo_Attributes_AsJson()
    {
        var log = new SentryLog(Timestamp, TraceId, SentryLogLevel.Trace, "message");
        log.SetAttribute("int", 1);
        log.SetAttribute("decimal", 2m);
        log.SetAttribute("null", null!);

        var document = log.ToJsonDocument(static (obj, writer, logger) => obj.WriteTo(writer, logger), _output);

        var attributes = document.RootElement.GetProperty("attributes");
        attributes.EnumerateObject().Select(property => property.Name).Should().Equal("int", "decimal");
        attributes.GetProperty("int").GetRawText().Should().Be("""{"value":1,"type":"integer"}""");
        attributes.GetProperty("decimal").GetRawText().Should().Be("""{"value":"2","type":"string"}""");
        Assert.Collection(_output.Entries,
            entry => entry.Message.Should().Match("*decimal*is not supported*"),
            entry => entry.Message.Should().Match("*null*is not supported*ignored*"));
    }
}

file static class DateTimeOffsetExtensions
{
    public static string GetTimestamp(this DateTimeOffset value)
    {
        var timestamp = value.ToUnixTimeMilliseconds() / 1_000.0;
        return timestamp.ToString(NumberFormatInfo.InvariantInfo);
    }
}

file static class JsonFormatterExtensions
{
    public static string Format(this DateTimeOffset value)
    {
        return value.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz", DateTimeFormatInfo.InvariantInfo);
    }

    public static string Format(this double value)
    {
        if (SentryRuntime.Current.IsNetFx() || SentryRuntime.Current.IsMono())
        {
            // since .NET Core 3.0, the Floating-Point Formatter returns the shortest roundtrippable string, rather than the exact string
            // e.g. on .NET Framework (Windows)
            // * 2.2.ToString() -> 2.2000000000000002
            // * 4.4.ToString() -> 4.4000000000000004
            // see https://devblogs.microsoft.com/dotnet/floating-point-parsing-and-formatting-improvements-in-net-core-3-0/

            var utf16Text = value.ToString("G17", NumberFormatInfo.InvariantInfo);
            var utf8Bytes = Encoding.UTF8.GetBytes(utf16Text);
            return Encoding.UTF8.GetString(utf8Bytes);
        }

        return value.ToString(NumberFormatInfo.InvariantInfo);
    }
}

file static class JsonDocumentExtensions
{
    private static readonly bool IsWindows = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);

    private static readonly JsonSerializerOptions Options = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
    };

    public static string ToIndentedJsonString(this JsonDocument document)
    {
        var json = JsonSerializer.Serialize(document, Options);

        // Standardize on \n on all platforms, for consistency in tests.
        return IsWindows ? json.Replace("\r\n", "\n") : json;
    }
}
