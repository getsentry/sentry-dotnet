using System.Text.Encodings.Web;
using Sentry.PlatformAbstractions;

namespace Sentry.Tests;

/// <summary>
/// See <see href="https://develop.sentry.dev/sdk/telemetry/metrics/"/>.
/// See also <see cref="Sentry.Tests.Protocol.TraceMetricTests"/>.
/// </summary>
public class SentryMetricTests
{
    private static readonly DateTimeOffset Timestamp = new(2025, 04, 22, 14, 51, 00, 789, TimeSpan.FromHours(2));
    private static readonly SentryId TraceId = SentryId.Create();
    private static readonly SpanId? SpanId = Sentry.SpanId.Create();

    private static readonly ISystemClock Clock = new MockClock(Timestamp);

    private readonly TestOutputDiagnosticLogger _output;

    public SentryMetricTests(ITestOutputHelper output)
    {
        _output = new TestOutputDiagnosticLogger(output);
    }

    [Fact]
    public void Create_Default_HasMinimalSpecification()
    {
        var metric = new SentryMetric<int>(Timestamp, TraceId, SentryMetricType.Counter, "sentry_tests.sentry_metric_tests.counter", 1);

        metric.Timestamp.Should().Be(Timestamp);
        metric.TraceId.Should().Be(TraceId);
        metric.Type.Should().Be(SentryMetricType.Counter);
        metric.Name.Should().Be("sentry_tests.sentry_metric_tests.counter");
        metric.Value.Should().Be(1);
        metric.SpanId.Should().BeNull();
        metric.Unit.Should().BeNull();
    }

    [Fact]
    public void Protocol_Default_VerifyAttributes()
    {
        var options = new SentryOptions
        {
            Environment = "my-environment",
            Release = "my-release",
        };
        var scope = new Scope(options) { Sdk = { Name = "Sentry.Test.SDK", Version = "1.2.3-test+Sentry" } };

        var metric = new SentryMetric<int>(Timestamp, TraceId, SentryMetricType.Counter, "sentry_tests.sentry_metric_tests.counter", 1)
        {
            SpanId = SpanId,
            Unit = "test_unit",
        };
        metric.SetAttribute("attribute", "value");
        metric.Attributes.SetDefaultAttributes(options, scope);

        metric.Timestamp.Should().Be(Timestamp);
        metric.TraceId.Should().Be(TraceId);
        metric.Type.Should().Be(SentryMetricType.Counter);
        metric.Name.Should().Be("sentry_tests.sentry_metric_tests.counter");
        metric.Value.Should().Be(1);
        metric.SpanId.Should().Be(SpanId);
        metric.Unit.Should().BeEquivalentTo("test_unit");

        metric.Attributes.ShouldContain("attribute", "value");
        metric.Attributes.ShouldContain("sentry.environment", options.Environment);
        metric.Attributes.ShouldContain("sentry.release", options.Release);
        metric.Attributes.ShouldContain("sentry.sdk.name", scope.Sdk.Name);
        metric.Attributes.ShouldContain("sentry.sdk.version", scope.Sdk.Version);
        metric.Attributes.ShouldNotContain<object>("not-found");
    }

    [Fact]
    public void SetDefaultAttributes_EmptyScopeSdk_UsesScopeDefaults()
    {
        var options = new SentryOptions();
        var metric = new SentryMetric<int>(Timestamp, TraceId, SentryMetricType.Counter, "sentry_tests.sentry_metric_tests.counter", 1);

        metric.Attributes.SetDefaultAttributes(options, new Scope(options));

        SdkVersion.Instance.Version.Should().NotBeNullOrWhiteSpace();
        metric.Attributes.ShouldContain("sentry.sdk.name", Constants.SdkName);
        metric.Attributes.ShouldContain("sentry.sdk.version", SdkVersion.Instance.Version);
    }

    [Fact]
    public void SetDefaultAttributes_SdkNameOnly_KeepsIntegrationName()
    {
        var options = new SentryOptions();
        var metric = new SentryMetric<int>(Timestamp, TraceId, SentryMetricType.Counter, "sentry_tests.sentry_metric_tests.counter", 1);

        // An integration sets the name but its version can be null. The fallback must not relabel it
        // with the default SDK name; only a fully unset SDK gets the default (see #5483).
        metric.Attributes.SetDefaultAttributes(options, new Scope(options) { Sdk = { Name = "sentry.dotnet.serilog" } });

        metric.Attributes.ShouldContain("sentry.sdk.name", "sentry.dotnet.serilog");
        metric.Attributes.ShouldNotContain<string>("sentry.sdk.version");
    }

    [Fact]
    public void WriteTo_Envelope_MinimalSerializedSentryMetric()
    {
        var options = new SentryOptions
        {
            Environment = "my-environment",
            Release = "my-release",
        };

        var metric = new SentryMetric<int>(Timestamp, TraceId, SentryMetricType.Counter, "sentry_tests.sentry_metric_tests.counter", 1);
        metric.Attributes.SetDefaultAttributes(options, null);

        var envelope = Envelope.FromMetric(new TraceMetric([metric]));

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
          "type": "trace_metric",
          "item_count": 1,
          "content_type": "application/vnd.sentry.items.trace-metric+json",
          "length": ?*
        }
        """);

        payload.ToIndentedJsonString().Should().Be($$"""
        {
          "items": [
            {
              "timestamp": {{Timestamp.GetTimestamp()}},
              "type": "counter",
              "name": "sentry_tests.sentry_metric_tests.counter",
              "value": 1,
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
    public void WriteTo_EnvelopeItem_MaximalSerializedSentryMetric()
    {
        var options = new SentryOptions
        {
            Environment = "my-environment",
            Release = "my-release",
        };

        var metric = new SentryMetric<int>(Timestamp, TraceId, SentryMetricType.Counter, "sentry_tests.sentry_metric_tests.counter", 1)
        {
            SpanId = SpanId,
            Unit = "test_unit",
        };
        metric.SetAttribute("string-attribute", "string-value");
        metric.SetAttribute("boolean-attribute", true);
        metric.SetAttribute("integer-attribute", 3);
        metric.SetAttribute("double-attribute", 4.4);
        metric.Attributes.SetDefaultAttributes(options, new Scope(options) { Sdk = { Name = "Sentry.Test.SDK", Version = "1.2.3-test+Sentry" } });

        var envelope = EnvelopeItem.FromMetric(new TraceMetric([metric]));

        using var stream = new MemoryStream();
        envelope.Serialize(stream, _output);
        stream.Seek(0, SeekOrigin.Begin);
        using var reader = new StreamReader(stream);
        var item = JsonDocument.Parse(reader.ReadLine()!);
        var payload = JsonDocument.Parse(reader.ReadLine()!);

        reader.EndOfStream.Should().BeTrue();

        item.ToIndentedJsonString().Should().Match("""
        {
          "type": "trace_metric",
          "item_count": 1,
          "content_type": "application/vnd.sentry.items.trace-metric+json",
          "length": ?*
        }
        """);

        payload.ToIndentedJsonString().Should().Be($$"""
        {
          "items": [
            {
              "timestamp": {{Timestamp.GetTimestamp()}},
              "type": "counter",
              "name": "sentry_tests.sentry_metric_tests.counter",
              "value": 1,
              "trace_id": "{{TraceId.ToString()}}",
              "span_id": "{{SpanId.ToString()}}",
              "unit": "test_unit",
              "attributes": {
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
    public void WriteTo_NumericValueType_Byte()
    {
        var metric = new SentryMetric<byte>(Timestamp, TraceId, SentryMetricType.Counter, "sentry_tests.sentry_metric_tests.counter", 1);

        var document = metric.ToJsonDocument<SentryMetric>(static (obj, writer, logger) => obj.WriteTo(writer, logger), _output);
        var value = document.RootElement.GetProperty("value");

        value.ValueKind.Should().Be(JsonValueKind.Number);
        value.TryGetByte(out var @byte).Should().BeTrue();
        @byte.Should().Be(1);

        _output.Entries.Should().BeEmpty();
    }

    [Fact]
    public void WriteTo_NumericValueType_Int16()
    {
        var metric = new SentryMetric<short>(Timestamp, TraceId, SentryMetricType.Counter, "sentry_tests.sentry_metric_tests.counter", 1);

        var document = metric.ToJsonDocument<SentryMetric>(static (obj, writer, logger) => obj.WriteTo(writer, logger), _output);
        var value = document.RootElement.GetProperty("value");

        value.ValueKind.Should().Be(JsonValueKind.Number);
        value.TryGetInt16(out var @short).Should().BeTrue();
        @short.Should().Be(1);

        _output.Entries.Should().BeEmpty();
    }

    [Fact]
    public void WriteTo_NumericValueType_Int32()
    {
        var metric = new SentryMetric<int>(Timestamp, TraceId, SentryMetricType.Counter, "sentry_tests.sentry_metric_tests.counter", 1);

        var document = metric.ToJsonDocument<SentryMetric>(static (obj, writer, logger) => obj.WriteTo(writer, logger), _output);
        var value = document.RootElement.GetProperty("value");

        value.ValueKind.Should().Be(JsonValueKind.Number);
        value.TryGetInt32(out var @int).Should().BeTrue();
        @int.Should().Be(1);

        _output.Entries.Should().BeEmpty();
    }

    [Fact]
    public void WriteTo_NumericValueType_Int64()
    {
        var metric = new SentryMetric<long>(Timestamp, TraceId, SentryMetricType.Counter, "sentry_tests.sentry_metric_tests.counter", 1);

        var document = metric.ToJsonDocument<SentryMetric>(static (obj, writer, logger) => obj.WriteTo(writer, logger), _output);
        var value = document.RootElement.GetProperty("value");

        value.ValueKind.Should().Be(JsonValueKind.Number);
        value.TryGetInt64(out var @long).Should().BeTrue();
        @long.Should().Be(1L);

        _output.Entries.Should().BeEmpty();
    }

    [Fact]
    public void WriteTo_NumericValueType_Single()
    {
        var metric = new SentryMetric<float>(Timestamp, TraceId, SentryMetricType.Counter, "sentry_tests.sentry_metric_tests.counter", 1);

        var document = metric.ToJsonDocument<SentryMetric>(static (obj, writer, logger) => obj.WriteTo(writer, logger), _output);
        var value = document.RootElement.GetProperty("value");

        value.ValueKind.Should().Be(JsonValueKind.Number);
        value.TryGetSingle(out var @float).Should().BeTrue();
        @float.Should().Be(1f);

        _output.Entries.Should().BeEmpty();
    }

    [Fact]
    public void WriteTo_NumericValueType_Double()
    {
        var metric = new SentryMetric<double>(Timestamp, TraceId, SentryMetricType.Counter, "sentry_tests.sentry_metric_tests.counter", 1);

        var document = metric.ToJsonDocument<SentryMetric>(static (obj, writer, logger) => obj.WriteTo(writer, logger), _output);
        var value = document.RootElement.GetProperty("value");

        value.ValueKind.Should().Be(JsonValueKind.Number);
        value.TryGetDouble(out var @double).Should().BeTrue();
        @double.Should().Be(1d);

        _output.Entries.Should().BeEmpty();
    }

#if DEBUG && (NET || NETCOREAPP)
    [Fact]
    public void WriteTo_NumericValueType_Decimal()
    {
        var metric = new SentryMetric<decimal>(Timestamp, TraceId, SentryMetricType.Counter, "sentry_tests.sentry_metric_tests.counter", 1);

        var exception = Assert.ThrowsAny<Exception>(() => metric.ToJsonDocument<SentryMetric>(static (obj, writer, logger) => obj.WriteTo(writer, logger), _output));
        exception.Message.Should().Contain($"Unhandled Metric Type {typeof(decimal)}.");
        exception.Message.Should().Contain("This instruction should be unreachable.");

        _output.Entries.Should().BeEmpty();
    }
#endif

    [Fact]
    public void WriteTo_Attributes_AsJson()
    {
        var metric = new SentryMetric<int>(Timestamp, TraceId, SentryMetricType.Counter, "sentry_tests.sentry_metric_tests.counter", 1);
        metric.SetAttribute("int", 1);
        metric.SetAttribute("decimal", 2m);
        metric.SetAttribute<object>("null", null!);

        var document = metric.ToJsonDocument<SentryMetric>(static (obj, writer, logger) => obj.WriteTo(writer, logger), _output);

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
