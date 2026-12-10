#nullable enable

namespace Sentry.Tests;

public partial class SentryMetricEmitterTests
{
    [Theory]
    [InlineData(SentryMetricType.Counter)]
    [InlineData(SentryMetricType.Gauge)]
    [InlineData(SentryMetricType.Distribution)]
    public void Emit_CapturesEnvelope(SentryMetricType type)
    {
        var metrics = _fixture.GetSut();

        Envelope envelope = null!;
        _fixture.Hub.CaptureEnvelope(Arg.Do<Envelope>(arg => envelope = arg));

        metrics.Emit<int>(type, 1, []);
        metrics.Flush();

        _fixture.Hub.Received(1).CaptureEnvelope(Arg.Any<Envelope>());
        _fixture.AssertEnvelopeWithoutAttributes<int>(envelope, type);
    }

    [Theory]
    [InlineData(SentryMetricType.Counter)]
    [InlineData(SentryMetricType.Gauge)]
    [InlineData(SentryMetricType.Distribution)]
    public void Emit_Attributes_CapturesEnvelope(SentryMetricType type)
    {
        var metrics = _fixture.GetSut();

        Envelope envelope = null!;
        _fixture.Hub.CaptureEnvelope(Arg.Do<Envelope>(arg => envelope = arg));

        metrics.Emit<int>(type, 1, [new KeyValuePair<string, object>("attribute-key", "attribute-value")]);
        metrics.Flush();

        _fixture.Hub.Received(1).CaptureEnvelope(Arg.Any<Envelope>());
        _fixture.AssertEnvelope<int>(envelope, type);
    }

    [Theory]
    [InlineData(SentryMetricType.Counter)]
    [InlineData(SentryMetricType.Gauge)]
    [InlineData(SentryMetricType.Distribution)]
    public void Emit_AttributesEnumerable_CapturesEnvelope(SentryMetricType type)
    {
        var metrics = _fixture.GetSut();

        Envelope envelope = null!;
        _fixture.Hub.CaptureEnvelope(Arg.Do<Envelope>(arg => envelope = arg));

        var attributes = new Dictionary<string, object> { ["attribute-key"] = "attribute-value" };
        metrics.EmitEnumerable<int>(type, 1, attributes);
        metrics.Flush();

        _fixture.Hub.Received(1).CaptureEnvelope(Arg.Any<Envelope>());
        _fixture.AssertEnvelope<int>(envelope, type);
    }

    [Theory]
    [InlineData(SentryMetricType.Counter)]
    [InlineData(SentryMetricType.Gauge)]
    [InlineData(SentryMetricType.Distribution)]
    public void Emit_Byte_CapturesEnvelope(SentryMetricType type)
    {
        var metrics = _fixture.GetSut();

        Envelope envelope = null!;
        _fixture.Hub.CaptureEnvelope(Arg.Do<Envelope>(arg => envelope = arg));

        metrics.Emit<byte>(type, 1, []);
        metrics.Flush();

        _fixture.Hub.Received(1).CaptureEnvelope(Arg.Any<Envelope>());
        _fixture.AssertEnvelopeWithoutAttributes<byte>(envelope, type);
    }

    [Theory]
    [InlineData(SentryMetricType.Counter)]
    [InlineData(SentryMetricType.Gauge)]
    [InlineData(SentryMetricType.Distribution)]
    public void Emit_Int16_CapturesEnvelope(SentryMetricType type)
    {
        var metrics = _fixture.GetSut();

        Envelope envelope = null!;
        _fixture.Hub.CaptureEnvelope(Arg.Do<Envelope>(arg => envelope = arg));

        metrics.Emit<short>(type, 1, []);
        metrics.Flush();

        _fixture.Hub.Received(1).CaptureEnvelope(Arg.Any<Envelope>());
        _fixture.AssertEnvelopeWithoutAttributes<short>(envelope, type);
    }

    [Theory]
    [InlineData(SentryMetricType.Counter)]
    [InlineData(SentryMetricType.Gauge)]
    [InlineData(SentryMetricType.Distribution)]
    public void Emit_Int32_CapturesEnvelope(SentryMetricType type)
    {
        var metrics = _fixture.GetSut();

        Envelope envelope = null!;
        _fixture.Hub.CaptureEnvelope(Arg.Do<Envelope>(arg => envelope = arg));

        metrics.Emit<int>(type, 1, []);
        metrics.Flush();

        _fixture.Hub.Received(1).CaptureEnvelope(Arg.Any<Envelope>());
        _fixture.AssertEnvelopeWithoutAttributes<int>(envelope, type);
    }

    [Theory]
    [InlineData(SentryMetricType.Counter)]
    [InlineData(SentryMetricType.Gauge)]
    [InlineData(SentryMetricType.Distribution)]
    public void Emit_Int64_CapturesEnvelope(SentryMetricType type)
    {
        var metrics = _fixture.GetSut();

        Envelope envelope = null!;
        _fixture.Hub.CaptureEnvelope(Arg.Do<Envelope>(arg => envelope = arg));

        metrics.Emit<long>(type, 1L, []);
        metrics.Flush();

        _fixture.Hub.Received(1).CaptureEnvelope(Arg.Any<Envelope>());
        _fixture.AssertEnvelopeWithoutAttributes<long>(envelope, type);
    }

    [Theory]
    [InlineData(SentryMetricType.Counter)]
    [InlineData(SentryMetricType.Gauge)]
    [InlineData(SentryMetricType.Distribution)]
    public void Emit_Single_CapturesEnvelope(SentryMetricType type)
    {
        var metrics = _fixture.GetSut();

        Envelope envelope = null!;
        _fixture.Hub.CaptureEnvelope(Arg.Do<Envelope>(arg => envelope = arg));

        metrics.Emit<float>(type, 1f, []);
        metrics.Flush();

        _fixture.Hub.Received(1).CaptureEnvelope(Arg.Any<Envelope>());
        _fixture.AssertEnvelopeWithoutAttributes<float>(envelope, type);
    }

    [Theory]
    [InlineData(SentryMetricType.Counter)]
    [InlineData(SentryMetricType.Gauge)]
    [InlineData(SentryMetricType.Distribution)]
    public void Emit_Double_CapturesEnvelope(SentryMetricType type)
    {
        var metrics = _fixture.GetSut();

        Envelope envelope = null!;
        _fixture.Hub.CaptureEnvelope(Arg.Do<Envelope>(arg => envelope = arg));

        metrics.Emit<double>(type, 1d, []);
        metrics.Flush();

        _fixture.Hub.Received(1).CaptureEnvelope(Arg.Any<Envelope>());
        _fixture.AssertEnvelopeWithoutAttributes<double>(envelope, type);
    }

    [Theory]
    [InlineData(SentryMetricType.Counter)]
    [InlineData(SentryMetricType.Gauge)]
    [InlineData(SentryMetricType.Distribution)]
    public void Emit_Decimal_DoesNotCaptureEnvelope(SentryMetricType type)
    {
        var metrics = _fixture.GetSut();

        metrics.Emit<decimal>(type, 1m, []);
        metrics.Flush();

        _fixture.Hub.Received(0).CaptureEnvelope(Arg.Any<Envelope>());
        var entry = _fixture.DiagnosticLogger.Dequeue();
        entry.Level.Should().Be(SentryLevel.Warning);
        entry.Message.Should().Be("{0} is unsupported type for Sentry Metrics. The only supported types are byte, short, int, long, float, and double.");
        _fixture.ClientReportRecorder.Received(1).RecordDiscardedEvent(DiscardReason.Invalid, DataCategory.TraceMetric);
        entry.Exception.Should().BeNull();
        entry.Args.Should().BeEquivalentTo([typeof(decimal)]);
    }

#if NET5_0_OR_GREATER
    [Theory]
    [InlineData(SentryMetricType.Counter)]
    [InlineData(SentryMetricType.Gauge)]
    [InlineData(SentryMetricType.Distribution)]
    public void Emit_Half_DoesNotCaptureEnvelope(SentryMetricType type)
    {
        var metrics = _fixture.GetSut();

        metrics.Emit<Half>(type, Half.One, []);
        metrics.Flush();

        _fixture.Hub.Received(0).CaptureEnvelope(Arg.Any<Envelope>());
        var entry = _fixture.DiagnosticLogger.Dequeue();
        entry.Level.Should().Be(SentryLevel.Warning);
        entry.Message.Should().Be("{0} is unsupported type for Sentry Metrics. The only supported types are byte, short, int, long, float, and double.");
        _fixture.ClientReportRecorder.Received(1).RecordDiscardedEvent(DiscardReason.Invalid, DataCategory.TraceMetric);
        entry.Exception.Should().BeNull();
        entry.Args.Should().BeEquivalentTo([typeof(Half)]);
    }
#endif

    [Theory]
    [InlineData(SentryMetricType.Counter)]
    [InlineData(SentryMetricType.Gauge)]
    [InlineData(SentryMetricType.Distribution)]
    public void Emit_Enum_DoesNotCaptureEnvelope(SentryMetricType type)
    {
        var metrics = _fixture.GetSut();

        metrics.Emit<StringComparison>(type, (StringComparison)1, []);
        metrics.Flush();

        _fixture.Hub.Received(0).CaptureEnvelope(Arg.Any<Envelope>());
        var entry = _fixture.DiagnosticLogger.Dequeue();
        entry.Level.Should().Be(SentryLevel.Warning);
        entry.Message.Should().Be("{0} is unsupported type for Sentry Metrics. The only supported types are byte, short, int, long, float, and double.");
        _fixture.ClientReportRecorder.Received(1).RecordDiscardedEvent(DiscardReason.Invalid, DataCategory.TraceMetric);
        entry.Exception.Should().BeNull();
        entry.Args.Should().BeEquivalentTo([typeof(StringComparison)]);
    }

#if NET
    [Theory]
    [InlineData(SentryMetricType.Counter)]
    [InlineData(SentryMetricType.Gauge)]
    [InlineData(SentryMetricType.Distribution)]
    public void Emit_TagList_CapturesEnvelope(SentryMetricType type)
    {
        var metrics = _fixture.GetSut();

        Envelope envelope = null!;
        _fixture.Hub.CaptureEnvelope(Arg.Do<Envelope>(arg => envelope = arg));

        var attributes = new TagList { { "attribute-key", "attribute-value" } };
        metrics.EmitTagList<int>(type, 1, attributes);
        metrics.Flush();

        _fixture.Hub.Received(1).CaptureEnvelope(Arg.Any<Envelope>());
        _fixture.AssertEnvelope<int>(envelope, type);
    }

    [Theory]
    [InlineData(SentryMetricType.Gauge)]
    [InlineData(SentryMetricType.Distribution)]
    public void Emit_TagList_MeasurementUnit_CapturesEnvelope(SentryMetricType type)
    {
        var metrics = _fixture.GetSut();

        Envelope envelope = null!;
        _fixture.Hub.CaptureEnvelope(Arg.Do<Envelope>(arg => envelope = arg));

        var attributes = new TagList { { "attribute-key", "attribute-value" } };
        metrics.EmitTagList<int>(type, 1, MeasurementUnit.Custom("measurement_unit"), attributes);
        metrics.Flush();

        _fixture.Hub.Received(1).CaptureEnvelope(Arg.Any<Envelope>());
        _fixture.AssertEnvelope<int>(envelope, type);
    }

    [Theory]
    [InlineData(SentryMetricType.Counter)]
    [InlineData(SentryMetricType.Gauge)]
    [InlineData(SentryMetricType.Distribution)]
    public void Emit_TagListBeyondInlineCapacity_CapturesAllAttributes(SentryMetricType type)
    {
        SentryMetric captured = null!;
        _fixture.Options.SetBeforeSendMetric(metric =>
        {
            captured = metric;
            return metric;
        });
        var metrics = _fixture.GetSut();

        var attributes = new TagList();
        for (var i = 0; i < 10; i++)
        {
            attributes.Add($"key-{i}", i);
        }
        attributes.Add("null-key", null);

        metrics.EmitTagList<int>(type, 1, attributes);

        for (var i = 0; i < 10; i++)
        {
            captured.TryGetAttribute($"key-{i}", out int value).Should().BeTrue();
            value.Should().Be(i);
        }
        captured.TryGetAttribute("null-key", out object? _).Should().BeFalse();
    }

    [Theory]
    [InlineData(SentryMetricType.Counter)]
    [InlineData(SentryMetricType.Gauge)]
    [InlineData(SentryMetricType.Distribution)]
    public void Emit_TagListWithDecimal_DoesNotCaptureEnvelope(SentryMetricType type)
    {
        var metrics = _fixture.GetSut();

        var attributes = new TagList { { "attribute-key", "attribute-value" } };
        metrics.EmitTagList<decimal>(type, 1m, attributes);
        metrics.Flush();

        _fixture.Hub.Received(0).CaptureEnvelope(Arg.Any<Envelope>());
        var entry = _fixture.DiagnosticLogger.Dequeue();
        entry.Level.Should().Be(SentryLevel.Warning);
        entry.Args.Should().BeEquivalentTo([typeof(decimal)]);
        _fixture.ClientReportRecorder.Received(1).RecordDiscardedEvent(DiscardReason.Invalid, DataCategory.TraceMetric);
    }
#endif

    [Theory]
    [InlineData(SentryMetricType.Counter, nameof(SentryMetricType.Counter), typeof(int))]
    [InlineData(SentryMetricType.Gauge, nameof(SentryMetricType.Gauge), typeof(int))]
    [InlineData(SentryMetricType.Distribution, nameof(SentryMetricType.Distribution), typeof(int))]
    public void Emit_Name_Null_DoesNotCaptureEnvelope(SentryMetricType type, string arg0, Type arg1)
    {
        var metrics = _fixture.GetSut();

        metrics.Emit<int>(type, null!, 1);
        metrics.Flush();

        _fixture.Hub.Received(0).CaptureEnvelope(Arg.Any<Envelope>());
        var entry = _fixture.DiagnosticLogger.Dequeue();
        entry.Level.Should().Be(SentryLevel.Warning);
        entry.Message.Should().Be("Name of metrics cannot be null or empty. Metric-Type: {0}; Value-Type: {1}");
        _fixture.ClientReportRecorder.Received(1).RecordDiscardedEvent(DiscardReason.Invalid, DataCategory.TraceMetric);
        entry.Exception.Should().BeNull();
        entry.Args.Should().BeEquivalentTo<object>([arg0, arg1]);
    }

    [Theory]
    [InlineData(SentryMetricType.Counter, nameof(SentryMetricType.Counter), typeof(int))]
    [InlineData(SentryMetricType.Gauge, nameof(SentryMetricType.Gauge), typeof(int))]
    [InlineData(SentryMetricType.Distribution, nameof(SentryMetricType.Distribution), typeof(int))]
    public void Emit_Name_Empty_DoesNotCaptureEnvelope(SentryMetricType type, string arg0, Type arg1)
    {
        var metrics = _fixture.GetSut();

        metrics.Emit<int>(type, "", 1);
        metrics.Flush();

        _fixture.Hub.Received(0).CaptureEnvelope(Arg.Any<Envelope>());
        var entry = _fixture.DiagnosticLogger.Dequeue();
        entry.Level.Should().Be(SentryLevel.Warning);
        entry.Message.Should().Be("Name of metrics cannot be null or empty. Metric-Type: {0}; Value-Type: {1}");
        _fixture.ClientReportRecorder.Received(1).RecordDiscardedEvent(DiscardReason.Invalid, DataCategory.TraceMetric);
        entry.Exception.Should().BeNull();
        entry.Args.Should().BeEquivalentTo<object>([arg0, arg1]);
    }

    [Theory]
    [InlineData(SentryMetricType.Counter, double.NaN)]
    [InlineData(SentryMetricType.Gauge, double.PositiveInfinity)]
    [InlineData(SentryMetricType.Distribution, double.NegativeInfinity)]
    public void Emit_Double_NonFinite_DoesNotCaptureEnvelope(SentryMetricType type, double value)
    {
        var metrics = _fixture.GetSut();

        metrics.Emit<double>(type, value, []);
        metrics.Flush();

        _fixture.Hub.Received(0).CaptureEnvelope(Arg.Any<Envelope>());
        var entry = _fixture.DiagnosticLogger.Dequeue();
        entry.Level.Should().Be(SentryLevel.Warning);
        entry.Message.Should().Be("Value of metrics must be a finite number. Metric-Type: {0}; Name: {1}; Value: {2}");
        _fixture.ClientReportRecorder.Received(1).RecordDiscardedEvent(DiscardReason.Invalid, DataCategory.TraceMetric);
        entry.Exception.Should().BeNull();
        entry.Args.Should().BeEquivalentTo<object>([type.ToString(), "sentry_tests.sentry_trace_metrics_tests.counter", value]);
    }

    [Theory]
    [InlineData(SentryMetricType.Counter, float.NaN)]
    [InlineData(SentryMetricType.Gauge, float.PositiveInfinity)]
    [InlineData(SentryMetricType.Distribution, float.NegativeInfinity)]
    public void Emit_Single_NonFinite_DoesNotCaptureEnvelope(SentryMetricType type, float value)
    {
        var metrics = _fixture.GetSut();

        metrics.Emit<float>(type, value, []);
        metrics.Flush();

        _fixture.Hub.Received(0).CaptureEnvelope(Arg.Any<Envelope>());
        var entry = _fixture.DiagnosticLogger.Dequeue();
        entry.Level.Should().Be(SentryLevel.Warning);
        entry.Message.Should().Be("Value of metrics must be a finite number. Metric-Type: {0}; Name: {1}; Value: {2}");
        _fixture.ClientReportRecorder.Received(1).RecordDiscardedEvent(DiscardReason.Invalid, DataCategory.TraceMetric);
        entry.Exception.Should().BeNull();
        entry.Args.Should().BeEquivalentTo<object>([type.ToString(), "sentry_tests.sentry_trace_metrics_tests.counter", value]);
    }

    [Fact]
    public void Type_EmitMethods_StringUnitParameterOverloadsAreObsoleteForForwardCompatibility()
    {
        var type = typeof(SentryMetricEmitter);

        type.Methods()
            .Where(method => method.IsPublic && method.ReturnType == typeof(void) && method.IsGenericMethod && method.Name.StartsWith("Emit"))
            .Should().NotBeEmpty().And.AllSatisfy(method =>
            {
                var unitParameter = method.GetParameters().SingleOrDefault(parameter => parameter.Name == "unit");

                if (unitParameter is null || unitParameter.ParameterType == typeof(MeasurementUnit))
                {
                    method.GetCustomAttribute<ObsoleteAttribute>().Should().BeNull("because Method '{0}' does not take a 'unit' as a 'string'", method);
                }
                else
                {
                    unitParameter.ParameterType.Should().Be(typeof(string));

                    var obsolete = method.GetCustomAttribute<ObsoleteAttribute>();
                    obsolete.Should().NotBeNull("because Method '{0}' does take a 'unit' as a 'string'", method);
                    obsolete.Message.Should().Be(SentryMetricEmitter.ObsoleteStringUnitForwardCompatibility);
                    obsolete.IsError.Should().BeFalse();
                }
            });
    }

    [Theory]
    [InlineData(SentryMetricType.Gauge)]
    [InlineData(SentryMetricType.Distribution)]
    public void Emit_Unit_String_CapturesEnvelope(SentryMetricType type)
    {
        var metrics = _fixture.GetSut();

        Envelope envelope = null!;
        _fixture.Hub.CaptureEnvelope(Arg.Do<Envelope>(arg => envelope = arg));

        metrics.Emit<int>(type, 1, "measurement_unit");
        metrics.Flush();

        _fixture.Hub.Received(1).CaptureEnvelope(Arg.Any<Envelope>());
        _fixture.AssertEnvelopeWithoutAttributes<int>(envelope, type);
    }

    [Theory]
    [InlineData(SentryMetricType.Gauge)]
    [InlineData(SentryMetricType.Distribution)]
    public void Emit_Unit_MeasurementUnit_CapturesEnvelope(SentryMetricType type)
    {
        var metrics = _fixture.GetSut();

        Envelope envelope = null!;
        _fixture.Hub.CaptureEnvelope(Arg.Do<Envelope>(arg => envelope = arg));

        metrics.Emit<int>(type, 1, MeasurementUnit.Custom("measurement_unit"));
        metrics.Flush();

        _fixture.Hub.Received(1).CaptureEnvelope(Arg.Any<Envelope>());
        _fixture.AssertEnvelopeWithoutAttributes<int>(envelope, type);
    }

    [Theory]
    [InlineData(SentryMetricType.Counter)]
    [InlineData(SentryMetricType.Gauge)]
    [InlineData(SentryMetricType.Distribution)]
    public void Emit_ArrayAttributes_CapturesEnvelope(SentryMetricType type)
    {
        var metrics = _fixture.GetSut();

        Envelope envelope = null!;
        _fixture.Hub.CaptureEnvelope(Arg.Do<Envelope>(arg => envelope = arg));

        KeyValuePair<string, object>[] attributes = [new("attribute-key", "attribute-value")];
        metrics.Emit<int>(type, 1, attributes);
        metrics.Flush();

        _fixture.Hub.Received(1).CaptureEnvelope(Arg.Any<Envelope>());
        _fixture.AssertEnvelope<int>(envelope, type);
    }

    [Theory]
    [InlineData(SentryMetricType.Gauge)]
    [InlineData(SentryMetricType.Distribution)]
    public void Emit_Unit_MeasurementUnit_ArrayAttributes_CapturesEnvelope(SentryMetricType type)
    {
        var metrics = _fixture.GetSut();

        Envelope envelope = null!;
        _fixture.Hub.CaptureEnvelope(Arg.Do<Envelope>(arg => envelope = arg));

        KeyValuePair<string, object>[] attributes = [new("attribute-key", "attribute-value")];
        metrics.Emit<int>(type, 1, MeasurementUnit.Custom("measurement_unit"), attributes);
        metrics.Flush();

        _fixture.Hub.Received(1).CaptureEnvelope(Arg.Any<Envelope>());
        _fixture.AssertEnvelope<int>(envelope, type);
    }
}

[Obsolete(SentryMetricEmitter.ObsoleteStringUnitForwardCompatibility)]
file static class SentryMetricEmitterExtensions
{
    public static void Emit<T>(this SentryMetricEmitter metrics, SentryMetricType type, T value, KeyValuePair<string, object>[] attributes) where T : struct
    {
        switch (type)
        {
            case SentryMetricType.Counter:
                metrics.EmitCounter<T>("sentry_tests.sentry_trace_metrics_tests.counter", value, attributes);
                break;
            case SentryMetricType.Gauge:
                metrics.EmitGauge<T>("sentry_tests.sentry_trace_metrics_tests.counter", value, "measurement_unit", attributes);
                break;
            case SentryMetricType.Distribution:
                metrics.EmitDistribution<T>("sentry_tests.sentry_trace_metrics_tests.counter", value, "measurement_unit", attributes);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(type), type, null);
        }
    }

    public static void Emit<T>(this SentryMetricEmitter metrics, SentryMetricType type, T value, MeasurementUnit unit, KeyValuePair<string, object>[] attributes) where T : struct
    {
        switch (type)
        {
            case SentryMetricType.Counter:
                throw new NotSupportedException($"{nameof(SentryMetric<>.Unit)} for {nameof(SentryMetricType.Counter)} is not supported.");
            case SentryMetricType.Gauge:
                metrics.EmitGauge<T>("sentry_tests.sentry_trace_metrics_tests.counter", value, unit, attributes);
                break;
            case SentryMetricType.Distribution:
                metrics.EmitDistribution<T>("sentry_tests.sentry_trace_metrics_tests.counter", value, unit, attributes);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(type), type, null);
        }
    }

    public static void Emit<T>(this SentryMetricEmitter metrics, SentryMetricType type, T value, ReadOnlySpan<KeyValuePair<string, object>> attributes) where T : struct
    {
        switch (type)
        {
            case SentryMetricType.Counter:
                metrics.EmitCounter<T>("sentry_tests.sentry_trace_metrics_tests.counter", value, attributes);
                break;
            case SentryMetricType.Gauge:
                metrics.EmitGauge<T>("sentry_tests.sentry_trace_metrics_tests.counter", value, "measurement_unit", attributes);
                break;
            case SentryMetricType.Distribution:
                metrics.EmitDistribution<T>("sentry_tests.sentry_trace_metrics_tests.counter", value, "measurement_unit", attributes);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(type), type, null);
        }
    }

#if NET
    public static void EmitTagList<T>(this SentryMetricEmitter metrics, SentryMetricType type, T value, TagList attributes) where T : struct
    {
        switch (type)
        {
            case SentryMetricType.Counter:
                metrics.EmitCounter<T>("sentry_tests.sentry_trace_metrics_tests.counter", value, in attributes);
                break;
            case SentryMetricType.Gauge:
                metrics.EmitGauge<T>("sentry_tests.sentry_trace_metrics_tests.counter", value, "measurement_unit", in attributes);
                break;
            case SentryMetricType.Distribution:
                metrics.EmitDistribution<T>("sentry_tests.sentry_trace_metrics_tests.counter", value, "measurement_unit", in attributes);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(type), type, null);
        }
    }

    public static void EmitTagList<T>(this SentryMetricEmitter metrics, SentryMetricType type, T value, MeasurementUnit unit, TagList attributes) where T : struct
    {
        switch (type)
        {
            case SentryMetricType.Counter:
                throw new NotSupportedException($"{nameof(SentryMetric<>.Unit)} for {nameof(SentryMetricType.Counter)} is not supported.");
            case SentryMetricType.Gauge:
                metrics.EmitGauge<T>("sentry_tests.sentry_trace_metrics_tests.counter", value, unit, in attributes);
                break;
            case SentryMetricType.Distribution:
                metrics.EmitDistribution<T>("sentry_tests.sentry_trace_metrics_tests.counter", value, unit, in attributes);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(type), type, null);
        }
    }
#endif

    public static void EmitEnumerable<T>(this SentryMetricEmitter metrics, SentryMetricType type, T value, IEnumerable<KeyValuePair<string, object>> attributes) where T : struct
    {
        switch (type)
        {
            case SentryMetricType.Counter:
                metrics.EmitCounter<T>("sentry_tests.sentry_trace_metrics_tests.counter", value, attributes);
                break;
            case SentryMetricType.Gauge:
                metrics.EmitGauge<T>("sentry_tests.sentry_trace_metrics_tests.counter", value, "measurement_unit", attributes);
                break;
            case SentryMetricType.Distribution:
                metrics.EmitDistribution<T>("sentry_tests.sentry_trace_metrics_tests.counter", value, "measurement_unit", attributes);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(type), type, null);
        }
    }

    public static void Emit<T>(this SentryMetricEmitter metrics, SentryMetricType type, string name, T value) where T : struct
    {
        switch (type)
        {
            case SentryMetricType.Counter:
                metrics.EmitCounter<T>(name, value);
                break;
            case SentryMetricType.Gauge:
                metrics.EmitGauge<T>(name, value, "measurement_unit");
                break;
            case SentryMetricType.Distribution:
                metrics.EmitDistribution<T>(name, value, "measurement_unit");
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(type), type, null);
        }
    }

    public static void Emit<T>(this SentryMetricEmitter metrics, SentryMetricType type, T value, string? unit) where T : struct
    {
        switch (type)
        {
            case SentryMetricType.Counter:
                throw new NotSupportedException($"{nameof(SentryMetric<>.Unit)} for {nameof(SentryMetricType.Counter)} is not supported.");
            case SentryMetricType.Gauge:
                metrics.EmitGauge<T>("sentry_tests.sentry_trace_metrics_tests.counter", value, unit);
                break;
            case SentryMetricType.Distribution:
                metrics.EmitDistribution<T>("sentry_tests.sentry_trace_metrics_tests.counter", value, unit);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(type), type, null);
        }
    }

    public static void Emit<T>(this SentryMetricEmitter metrics, SentryMetricType type, T value, MeasurementUnit unit) where T : struct
    {
        switch (type)
        {
            case SentryMetricType.Counter:
                throw new NotSupportedException($"{nameof(SentryMetric<>.Unit)} for {nameof(SentryMetricType.Counter)} is not supported.");
            case SentryMetricType.Gauge:
                metrics.EmitGauge<T>("sentry_tests.sentry_trace_metrics_tests.counter", value, unit);
                break;
            case SentryMetricType.Distribution:
                metrics.EmitDistribution<T>("sentry_tests.sentry_trace_metrics_tests.counter", value, unit);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(type), type, null);
        }
    }
}
