namespace Sentry.Tests.Protocol;

public class SentryAttributeSerializerTests
{
    private readonly InMemoryDiagnosticLogger _logger = new();

    public static TheoryData<object, string, string> Values()
    {
        var data = new TheoryData<object, string, string>
        {
            { sbyte.MinValue, """{"value":-128,"type":"integer"}""", null },
            { byte.MaxValue, """{"value":255,"type":"integer"}""", null },
            { short.MinValue, """{"value":-32768,"type":"integer"}""", null },
            { ushort.MaxValue, """{"value":65535,"type":"integer"}""", null },
            { int.MinValue, """{"value":-2147483648,"type":"integer"}""", null },
            { uint.MaxValue, """{"value":4294967295,"type":"integer"}""", null },
            { long.MinValue, """{"value":-9223372036854775808,"type":"integer"}""", null },
            { ulong.MaxValue, """{"value":"18446744073709551615","type":"string"}""", "*ulong*is not supported*overflow*" },
            { 1f, """{"value":1,"type":"double"}""", null },
            { 2d, """{"value":2,"type":"double"}""", null },
            { 3m, """{"value":"3","type":"string"}""", "*decimal*is not supported*overflow*" },
            { true, """{"value":true,"type":"boolean"}""", null },
            { 'c', """{"value":"c","type":"string"}""", null },
            { "string", """{"value":"string","type":"string"}""", null },
            { new KeyValuePair<string, string>("key", "value"), """{"value":"[key, value]","type":"string"}""", "*System.Collections.Generic.KeyValuePair`2[System.String,System.String]*is not supported*ToString*" },
        };
#if NET5_0_OR_GREATER
        data.Add(nint.MinValue, $$"""{"value":{{nint.MinValue.ToString(NumberFormatInfo.InvariantInfo)}},"type":"integer"}""", null);
        data.Add(nuint.MaxValue, $$"""{"value":"{{nuint.MaxValue.ToString(NumberFormatInfo.InvariantInfo)}}","type":"string"}""", "*nuint*is not supported*64-bit*");
#endif
        return data;
    }

    [Theory]
    [MemberData(nameof(Values))]
    public void WriteAttribute_Object_WritesValueAndType(object value, string expectedJson, string expectedWarning)
    {
        var json = Serialize(writer => SentryAttributeSerializer.WriteAttribute(writer, "attribute", value, _logger));

        json.GetProperty("attribute").GetRawText().Should().Be(expectedJson);
        AssertWarning(expectedWarning);
    }

    [Theory]
    [MemberData(nameof(Values))]
    public void WriteAttribute_UntypedSentryAttribute_WritesValueAndType(object value, string expectedJson, string expectedWarning)
    {
        var json = Serialize(writer => SentryAttributeSerializer.WriteAttribute(writer, "attribute", new SentryAttribute(value), _logger));

        json.GetProperty("attribute").GetRawText().Should().Be(expectedJson);
        AssertWarning(expectedWarning);
    }

    [Theory]
    [InlineData("string", "string", """{"value":"string","type":"string"}""")]
    [InlineData(1, "integer", """{"value":1,"type":"integer"}""")]
    public void WriteAttribute_TypedSentryAttribute_WritesValueAndType(object value, string type, string expectedJson)
    {
        var json = Serialize(writer => SentryAttributeSerializer.WriteAttribute(writer, "attribute", new SentryAttribute(value, type), _logger));

        json.GetProperty("attribute").GetRawText().Should().Be(expectedJson);
        _logger.Entries.Should().BeEmpty();
    }

    [Fact]
    public void WriteAttribute_NullObject_SkipsWithWarning()
    {
        var json = Serialize(writer => SentryAttributeSerializer.WriteAttribute(writer, "attribute", (object)null, _logger));

        json.EnumerateObject().Should().BeEmpty();
        AssertWarning("*null*is not supported*ignored*");
    }

    [Fact]
    public void WriteAttribute_NullSentryAttribute_SkipsWithWarning()
    {
        var json = Serialize(writer => SentryAttributeSerializer.WriteAttribute(writer, "attribute", new SentryAttribute(null!), _logger));

        json.EnumerateObject().Should().BeEmpty();
        AssertWarning("*null*is not supported*ignored*");
    }

    [Theory]
    [InlineData(float.NaN, "NaN")]
    [InlineData(float.PositiveInfinity, "Infinity")]
    [InlineData(float.NegativeInfinity, "-Infinity")]
    [InlineData(double.NaN, "NaN")]
    [InlineData(double.PositiveInfinity, "Infinity")]
    [InlineData(double.NegativeInfinity, "-Infinity")]
    public void WriteAttribute_NonFiniteFloatingPoint_WritesString(object value, string expected)
    {
        var json = Serialize(writer => SentryAttributeSerializer.WriteAttribute(writer, "attribute", value, _logger));

        var attribute = json.GetProperty("attribute");
        attribute.GetProperty("value").GetString().Should().Be(expected);
        attribute.GetProperty("type").GetString().Should().Be("string");
        _logger.Entries.Should().ContainSingle().Which.Level.Should().Be(SentryLevel.Warning);
    }

    private static JsonElement Serialize(Action<Utf8JsonWriter> writeAttribute)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writeAttribute(writer);
            writer.WriteEndObject();
        }

        using var document = JsonDocument.Parse(stream.ToArray());
        return document.RootElement.Clone();
    }

    private void AssertWarning(string expectedWarning)
    {
        if (expectedWarning is null)
        {
            _logger.Entries.Should().BeEmpty();
        }
        else
        {
            var entry = _logger.Entries.Should().ContainSingle().Which;
            entry.Level.Should().Be(SentryLevel.Warning);
            string.Format(CultureInfo.InvariantCulture, entry.Message, entry.Args).Should().Match(expectedWarning);
        }
    }
}
