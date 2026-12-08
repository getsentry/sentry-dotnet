namespace Sentry.Tests.Protocol;

public class UserTests
{
    private readonly IDiagnosticLogger _testOutputLogger;

    public UserTests(ITestOutputHelper output)
    {
        _testOutputLogger = new TestOutputDiagnosticLogger(output);
    }

    [Fact]
    public void SerializeObject_AllPropertiesSetToNonDefault_SerializesValidObject()
    {
        var sut = new SentryUser
        {
            Id = "user-id",
            Username = "user-name",
            Email = "test@sentry.io",
            IpAddress = "::1",
            Other = new Dictionary<string, string> { { "testCustomValueKey", "testCustomValue" } }
        };

        var actual = sut.ToJsonString(_testOutputLogger, indented: true);

        Assert.Equal("""
            {
              "id": "user-id",
              "username": "user-name",
              "email": "test@sentry.io",
              "ip_address": "::1",
              "other": {
                "testCustomValueKey": "testCustomValue"
              }
            }
            """,
            actual);
    }

    [Fact]
    public void Clone_CopyValues()
    {
        var sut = new SentryUser
        {
            Id = "id",
            Email = "emal@sentry.io",
            IpAddress = "::1",
            Username = "user",
            Other = new Dictionary<string, string>
            {
                {"testCustomValueKey", "testCustomValue"}
            }
        };

        var clone = sut.Clone();

        Assert.Equal(sut.Id, clone.Id);
        Assert.Equal(sut.Username, clone.Username);
        Assert.Equal(sut.Email, clone.Email);
        Assert.Equal(sut.IpAddress, clone.IpAddress);
        Assert.Equal(sut.Other, clone.Other);
    }

    [Fact]
    public void CopyTo_EmptyOther_TargetNotNotified()
    {
        var notified = false;
        var target = new SentryUser { PropertyChanged = _ => notified = true };
        var source = new SentryUser { Other = new Dictionary<string, string>() };

        source.CopyTo(target);

        Assert.False(notified);
    }

    [Fact]
    public void Other_SetToNull_ReturnsEmptyDictionary()
    {
        var sut = new SentryUser { Other = new Dictionary<string, string> { ["plan"] = "pro" } };

        sut.Other = null!;

        Assert.Empty(sut.Other);
    }

    [Fact]
    public void Other_AssignedDictionary_IsReadOnlyDictionary()
    {
        var sut = new SentryUser { Other = new Dictionary<string, string> { ["plan"] = "pro" } };

        var other = Assert.IsAssignableFrom<IReadOnlyDictionary<string, string>>(sut.Other);

        Assert.Equal("pro", other["plan"]);
    }

    [Theory]
    [MemberData(nameof(TestCases))]
    public void SerializeObject_TestCase_SerializesAsExpected((SentryUser user, string serialized) @case)
    {
        var actual = @case.user.ToJsonString(_testOutputLogger);
        Assert.Equal(@case.serialized, actual);
    }

    public static IEnumerable<object[]> TestCases()
    {
        yield return new object[] { (new SentryUser(), "{}") };
        yield return new object[] { (new SentryUser { Id = "some id" }, """{"id":"some id"}""") };
        yield return new object[] { (new SentryUser { Username = "some username" }, """{"username":"some username"}""") };
        yield return new object[] { (new SentryUser { Email = "some email" }, """{"email":"some email"}""") };
        yield return new object[] { (new SentryUser { IpAddress = "some ipAddress" }, """{"ip_address":"some ipAddress"}""") };

        var other = new Dictionary<string, string> { { "testCustomValueKey", "testCustomValue" } };
        yield return new object[] { (new SentryUser { Other = other }, """{"other":{"testCustomValueKey":"testCustomValue"}}""") };
    }
}
