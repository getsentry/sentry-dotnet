namespace Sentry.Tests;

public class HttpStatusCodeRangeTests
{
    [Fact]
    public void HttpStatusCodeRange_Includes_Start()
    {
        // Arrange
        var start = 100;
        var end = 200;
        HttpStatusCodeRange sut = (start, end);

        // Act
        var inRange = sut.Contains(100);

        // Assert
        inRange.Should().BeTrue();
    }

    [Fact]
    public void HttpStatusCodeRange_Includes_End()
    {
        // Arrange
        var start = 100;
        var end = 200;

        HttpStatusCodeRange sut = (start, end);

        // Act
        var inRange = sut.Contains(200);

        // Assert
        inRange.Should().BeTrue();
    }

    [Fact]
    public void HttpStatusCodeRange_Excludes_BelowStart()
    {
        // Arrange
        var start = 100;
        var end = 200;
        HttpStatusCodeRange sut = (start, end);

        // Act
        var inRange = sut.Contains(99);

        // Assert
        inRange.Should().BeFalse();
    }

    [Fact]
    public void HttpStatusCodeRange_Excludes_AboveEnd()
    {
        // Arrange
        var start = 100;
        var end = 200;
        HttpStatusCodeRange sut = (start, end);

        // Act
        var inRange = sut.Contains(201);

        // Assert
        inRange.Should().BeFalse();
    }

    [Fact]
    public void HttpStatusCodeRange_Start_After_End_Throws()
    {
        // Arrange
        var start = 200;
        var end = 100;

        // Act & Assert
        Assert.ThrowsAny<ArgumentOutOfRangeException>(() => new HttpStatusCodeRange(start, end));
    }

    [Fact]
    public void HttpStatusCodeRange_Matches_SingleStatusCode()
    {
        // Arrange
        HttpStatusCodeRange sut = HttpStatusCode.InternalServerError;

        // Act
        var inRange = sut.Contains(HttpStatusCode.InternalServerError);

        // Assert
        inRange.Should().BeTrue();
    }

    [Theory]
    [InlineData("404", 404, 404)]
    [InlineData("305-399", 305, 399)]
    [InlineData(" 305 - 399 ", 305, 399)]
    public void Parse_ValidValue_ReturnsRange(string value, int start, int end)
    {
        HttpStatusCodeRange.Parse(value).Should().Be(new HttpStatusCodeRange(start, end));
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("-404")]
    [InlineData("404-")]
    [InlineData("400-404-410")]
    [InlineData("399-305")]
    public void Parse_InvalidValue_ThrowsFormatException(string value)
    {
        var act = () => HttpStatusCodeRange.Parse(value);

        act.Should().Throw<FormatException>().WithMessage($"'{value}'*");
    }
}
