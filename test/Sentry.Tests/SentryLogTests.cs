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
        var options = new SentryOptions { ServerName = "my-server", AttachServerName = false };
        var log = new SentryLog(Timestamp, TraceId, SentryLogLevel.Info, "message");

        log.SetDefaultAttributes(options, new Scope(options));

        log.Attributes.ShouldContain("server.address", "my-server");
    }

    [Fact]
    public void SetDefaultAttributes_SendDefaultPii_SetsServerAddressToMachineName()
    {
        var options = new SentryOptions { AttachServerName = true, SendDefaultPii = true };
        var log = new SentryLog(Timestamp, TraceId, SentryLogLevel.Info, "message");

        log.SetDefaultAttributes(options, new Scope(options));

        log.Attributes.ShouldContain("server.address", Environment.MachineName);
    }

    [Fact]
    public void SetDefaultAttributes_AttachServerNameFalse_OmitsServerAddress()
    {
        var options = new SentryOptions { AttachServerName = false, SendDefaultPii = true };
        options.ConfigureDataCollection();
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
    public void WriteTo_MessageParameters_AsAttributes()
    {
        var log = new SentryLog(Timestamp, TraceId, SentryLogLevel.Trace, "message")
        {
            Parameters =
            [
                new KeyValuePair<string, object>("00", sbyte.MinValue),
                new KeyValuePair<string, object>("01", byte.MaxValue),
                new KeyValuePair<string, object>("02", short.MinValue),
                new KeyValuePair<string, object>("03", ushort.MaxValue),
                new KeyValuePair<string, object>("04", int.MinValue),
                new KeyValuePair<string, object>("05", uint.MaxValue),
                new KeyValuePair<string, object>("06", long.MinValue),
                new KeyValuePair<string, object>("07", ulong.MaxValue),
#if NET5_0_OR_GREATER
                new KeyValuePair<string, object>("08", nint.MinValue),
                new KeyValuePair<string, object>("09", nuint.MaxValue),
#endif
                new KeyValuePair<string, object>("10", 1f),
                new KeyValuePair<string, object>("11", 2d),
                new KeyValuePair<string, object>("12", 3m),
                new KeyValuePair<string, object>("13", true),
                new KeyValuePair<string, object>("14", 'c'),
                new KeyValuePair<string, object>("15", "string"),
#if (NETCOREAPP2_0_OR_GREATER || NETSTANDARD2_1_OR_GREATER)
                new KeyValuePair<string, object>("16", KeyValuePair.Create("key", "value")),
#else
                new KeyValuePair<string, object>("16", new KeyValuePair<string, string>("key", "value")),
#endif
                new KeyValuePair<string, object>("17", null),
            ],
        };

        var document = log.ToJsonDocument(static (obj, writer, logger) => obj.WriteTo(writer, logger), _output);
        var attributes = document.RootElement.GetProperty("attributes");
        Assert.Collection(attributes.EnumerateObject().ToArray(),
            property => property.AssertAttributeInteger("sentry.message.parameter.00", json => json.GetSByte(), sbyte.MinValue),
            property => property.AssertAttributeInteger("sentry.message.parameter.01", json => json.GetByte(), byte.MaxValue),
            property => property.AssertAttributeInteger("sentry.message.parameter.02", json => json.GetInt16(), short.MinValue),
            property => property.AssertAttributeInteger("sentry.message.parameter.03", json => json.GetUInt16(), ushort.MaxValue),
            property => property.AssertAttributeInteger("sentry.message.parameter.04", json => json.GetInt32(), int.MinValue),
            property => property.AssertAttributeInteger("sentry.message.parameter.05", json => json.GetUInt32(), uint.MaxValue),
            property => property.AssertAttributeInteger("sentry.message.parameter.06", json => json.GetInt64(), long.MinValue),
            property => property.AssertAttributeString("sentry.message.parameter.07", json => json.GetString(), ulong.MaxValue.ToString(NumberFormatInfo.InvariantInfo)),
#if NET5_0_OR_GREATER
            property => property.AssertAttributeInteger("sentry.message.parameter.08", json => json.GetInt64(), nint.MinValue),
            property => property.AssertAttributeString("sentry.message.parameter.09", json => json.GetString(), nuint.MaxValue.ToString(NumberFormatInfo.InvariantInfo)),
#endif
            property => property.AssertAttributeDouble("sentry.message.parameter.10", json => json.GetSingle(), 1f),
            property => property.AssertAttributeDouble("sentry.message.parameter.11", json => json.GetDouble(), 2d),
            property => property.AssertAttributeString("sentry.message.parameter.12", json => json.GetString(), 3m.ToString(NumberFormatInfo.InvariantInfo)),
            property => property.AssertAttributeBoolean("sentry.message.parameter.13", json => json.GetBoolean(), true),
            property => property.AssertAttributeString("sentry.message.parameter.14", json => json.GetString(), "c"),
            property => property.AssertAttributeString("sentry.message.parameter.15", json => json.GetString(), "string"),
            property => property.AssertAttributeString("sentry.message.parameter.16", json => json.GetString(), "[key, value]")
        );
        Assert.Collection(_output.Entries,
            entry => entry.Message.Should().Match("*ulong*is not supported*overflow*"),
#if NET5_0_OR_GREATER
            entry => entry.Message.Should().Match("*nuint*is not supported*64-bit*"),
#endif
            entry => entry.Message.Should().Match("*decimal*is not supported*overflow*"),
            entry => entry.Message.Should().Match("*System.Collections.Generic.KeyValuePair`2[System.String,System.String]*is not supported*ToString*"),
            entry => entry.Message.Should().Match("*null*is not supported*ignored*")
        );
    }

    [Fact]
    public void WriteTo_NonFiniteAttributes_AsString()
    {
        var log = new SentryLog(Timestamp, TraceId, SentryLogLevel.Trace, "message");
        log.SetAttribute("float.nan", float.NaN);
        log.SetAttribute("float.positive-infinity", float.PositiveInfinity);
        log.SetAttribute("double.nan", double.NaN);
        log.SetAttribute("double.negative-infinity", double.NegativeInfinity);

        var document = log.ToJsonDocument(static (obj, writer, logger) => obj.WriteTo(writer, logger), _output);
        var attributes = document.RootElement.GetProperty("attributes");
        Assert.Collection(attributes.EnumerateObject().ToArray(),
            property => property.AssertAttributeString("float.nan", json => json.GetString(), "NaN"),
            property => property.AssertAttributeString("float.positive-infinity", json => json.GetString(), "Infinity"),
            property => property.AssertAttributeString("double.nan", json => json.GetString(), "NaN"),
            property => property.AssertAttributeString("double.negative-infinity", json => json.GetString(), "-Infinity")
        );
        _output.Entries.Should().HaveCount(4).And.AllSatisfy(entry =>
        {
            entry.Level.Should().Be(SentryLevel.Warning);
            entry.Message.Should().Match("Non-finite value*is not supported*type double*");
        });
    }

    [Fact]
    public void WriteTo_Attributes_AsJson()
    {
        var log = new SentryLog(Timestamp, TraceId, SentryLogLevel.Trace, "message");
        log.SetAttribute("sbyte", sbyte.MinValue);
        log.SetAttribute("byte", byte.MaxValue);
        log.SetAttribute("short", short.MinValue);
        log.SetAttribute("ushort", ushort.MaxValue);
        log.SetAttribute("int", int.MinValue);
        log.SetAttribute("uint", uint.MaxValue);
        log.SetAttribute("long", long.MinValue);
        log.SetAttribute("ulong", ulong.MaxValue);
#if NET5_0_OR_GREATER
        log.SetAttribute("nint", nint.MinValue);
        log.SetAttribute("nuint", nuint.MaxValue);
#endif
        log.SetAttribute("float", 1f);
        log.SetAttribute("double", 2d);
        log.SetAttribute("decimal", 3m);
        log.SetAttribute("bool", true);
        log.SetAttribute("char", 'c');
        log.SetAttribute("string", "string");
#if (NETCOREAPP2_0_OR_GREATER || NETSTANDARD2_1_OR_GREATER)
        log.SetAttribute("object", KeyValuePair.Create("key", "value"));
#else
        log.SetAttribute("object", new KeyValuePair<string, string>("key", "value"));
#endif
        log.SetAttribute("null", null!);

        var document = log.ToJsonDocument(static (obj, writer, logger) => obj.WriteTo(writer, logger), _output);
        var attributes = document.RootElement.GetProperty("attributes");
        Assert.Collection(attributes.EnumerateObject().ToArray(),
            property => property.AssertAttributeInteger("sbyte", json => json.GetSByte(), sbyte.MinValue),
            property => property.AssertAttributeInteger("byte", json => json.GetByte(), byte.MaxValue),
            property => property.AssertAttributeInteger("short", json => json.GetInt16(), short.MinValue),
            property => property.AssertAttributeInteger("ushort", json => json.GetUInt16(), ushort.MaxValue),
            property => property.AssertAttributeInteger("int", json => json.GetInt32(), int.MinValue),
            property => property.AssertAttributeInteger("uint", json => json.GetUInt32(), uint.MaxValue),
            property => property.AssertAttributeInteger("long", json => json.GetInt64(), long.MinValue),
            property => property.AssertAttributeString("ulong", json => json.GetString(), ulong.MaxValue.ToString(NumberFormatInfo.InvariantInfo)),
#if NET5_0_OR_GREATER
            property => property.AssertAttributeInteger("nint", json => json.GetInt64(), nint.MinValue),
            property => property.AssertAttributeString("nuint", json => json.GetString(), nuint.MaxValue.ToString(NumberFormatInfo.InvariantInfo)),
#endif
            property => property.AssertAttributeDouble("float", json => json.GetSingle(), 1f),
            property => property.AssertAttributeDouble("double", json => json.GetDouble(), 2d),
            property => property.AssertAttributeString("decimal", json => json.GetString(), 3m.ToString(NumberFormatInfo.InvariantInfo)),
            property => property.AssertAttributeBoolean("bool", json => json.GetBoolean(), true),
            property => property.AssertAttributeString("char", json => json.GetString(), "c"),
            property => property.AssertAttributeString("string", json => json.GetString(), "string"),
            property => property.AssertAttributeString("object", json => json.GetString(), "[key, value]")
        );
        Assert.Collection(_output.Entries,
            entry => entry.Message.Should().Match("*ulong*is not supported*overflow*"),
#if NET5_0_OR_GREATER
            entry => entry.Message.Should().Match("*nuint*is not supported*64-bit*"),
#endif
            entry => entry.Message.Should().Match("*decimal*is not supported*overflow*"),
            entry => entry.Message.Should().Match("*System.Collections.Generic.KeyValuePair`2[System.String,System.String]*is not supported*ToString*"),
            entry => entry.Message.Should().Match("*null*is not supported*ignored*")
        );
    }
}

file static class AssertExtensions
{
    public static void AssertAttributeString<T>(this JsonProperty attribute, string name, Func<JsonElement, T> getValue, T value)
    {
        attribute.AssertAttribute(name, "string", getValue, value);
    }

    public static void AssertAttributeBoolean<T>(this JsonProperty attribute, string name, Func<JsonElement, T> getValue, T value)
    {
        attribute.AssertAttribute(name, "boolean", getValue, value);
    }

    public static void AssertAttributeInteger<T>(this JsonProperty attribute, string name, Func<JsonElement, T> getValue, T value)
    {
        attribute.AssertAttribute(name, "integer", getValue, value);
    }

    public static void AssertAttributeDouble<T>(this JsonProperty attribute, string name, Func<JsonElement, T> getValue, T value)
    {
        attribute.AssertAttribute(name, "double", getValue, value);
    }

    private static void AssertAttribute<T>(this JsonProperty attribute, string name, string type, Func<JsonElement, T> getValue, T value)
    {
        Assert.Equal(name, attribute.Name);
        Assert.Collection(attribute.Value.EnumerateObject().ToArray(),
            property =>
            {
                Assert.Equal("value", property.Name);
                Assert.Equal(value, getValue(property.Value));
            }, property =>
            {
                Assert.Equal("type", property.Name);
                Assert.Equal(type, property.Value.GetString());
            });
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
