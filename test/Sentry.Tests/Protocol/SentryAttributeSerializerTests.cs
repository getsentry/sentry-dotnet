namespace Sentry.Tests.Protocol;

public class SentryAttributeSerializerTests
{
    private readonly InMemoryDiagnosticLogger _logger = new();

    [Theory]
    [InlineData(float.NaN, "NaN")]
    [InlineData(float.PositiveInfinity, "Infinity")]
    [InlineData(float.NegativeInfinity, "-Infinity")]
    [InlineData(double.NaN, "NaN")]
    [InlineData(double.PositiveInfinity, "Infinity")]
    [InlineData(double.NegativeInfinity, "-Infinity")]
    public void WriteAttribute_NonFiniteFloatingPoint_WritesString(object value, string expected)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            SentryAttributeSerializer.WriteAttribute(writer, "attribute", value, _logger);
            writer.WriteEndObject();
        }

        using var document = JsonDocument.Parse(stream.ToArray());
        var attribute = document.RootElement.GetProperty("attribute");
        attribute.GetProperty("value").GetString().Should().Be(expected);
        attribute.GetProperty("type").GetString().Should().Be("string");
        _logger.Entries.Should().ContainSingle().Which.Level.Should().Be(SentryLevel.Warning);
    }
}
