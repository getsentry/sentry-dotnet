using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using FluentAssertions;
using Foundation;
using Sentry.Cocoa.Extensions;
using Xunit;

namespace Sentry.Tests.Platforms.iOS;

public class CocoaExtensionsTests
{
    [Fact]
    public void CopyToCocoaSentryEvent_CopiesProperties()
    {
        var evt = new SentryEvent(new Exception("Test Exception"));

        evt.Level = SentryLevel.Debug;
        evt.ServerName = "test server name";
        evt.Distribution = "test distribution";
        evt.Logger = "test logger";
        evt.Release = "test release";
        evt.Environment = "test environment";
        evt.TransactionName = "test transaction name";
        evt.Message = new SentryMessage { Params = ["Test"] };
        evt.SetTag("TestTagKey", "TestTagValue");
        evt.AddBreadcrumb(new Breadcrumb("test breadcrumb", "test type"));
        evt.SetExtra("TestExtraKey", "TestExtraValue");
        evt.User = new SentryUser
        {
            Id = "user id",
            Username = "test",
            Email = "test@sentry.io",
            IpAddress = "127.0.0.1"
        };

        var native = new CocoaSdk.SentryObjCEvent();
        evt.CopyToCocoaSentryEvent(native);

        AssertEqual(evt, native);

        // message - native does not copy this over to dotnet
        native.Message.Should().NotBeNull("Message should not be null");
        native.Message.Params.Should().NotBeNull("Message params should not be null");
        native.Message.Params.First().Should().Be(evt.Message!.Params!.First().ToString());
    }


    [Fact]
    public void ToSentryEvent_ConvertToManaged()
    {
        var native = new CocoaSdk.SentryObjCEvent();

        native.Timestamp = DateTimeOffset.UtcNow.ToNSDate();
        native.Level = Sentry.CocoaSdk.SentryObjCLevel.Debug;
        native.ServerName = "native server name";
        native.Dist = "native dist";
        native.Logger = "native logger";
        native.ReleaseName = "native release";
        native.Environment = "native env";
        native.Transaction = "native transaction";
        native.Message = new SentryMessage { Params = ["Test"] }.ToCocoaSentryMessage();
        native.Tags = new Dictionary<string, string> { { "TestTagKey", "TestTagValue" } }.ToNSDictionaryStrings();
        native.Extra = new Dictionary<string, string> { { "TestExtraKey", "TestExtraValue" } }.ToNSDictionary();
        native.Error = new NSError(new NSString("Test Error"), IntPtr.Zero);
        native.Breadcrumbs =
        [
            new CocoaSdk.SentryObjCBreadcrumb(CocoaSdk.SentryObjCLevel.Debug, "category")
        ];
        native.User = new CocoaSdk.SentryObjCUser
        {
            UserId = "user id",
            Username = "test",
            Email = "test@sentry.io",
            IpAddress = "127.0.0.1"
        };
        var managed = native.ToSentryEvent();
        AssertEqual(managed, native);
    }

    [Fact]
    public void ToSentryEvent_NativeCrash_HasSentryExceptionsButNoException()
    {
        using var crash = new CocoaSdk.SentryObjCException("Signal 11, Code 0", "SIGSEGV");
        using var native = new CocoaSdk.SentryObjCEvent { Exceptions = [crash] };

        var managed = native.ToSentryEvent();

        managed!.Exception.Should().BeNull();
        var exception = managed.SentryExceptions.Should().ContainSingle().Subject;
        exception.Type.Should().Be("SIGSEGV");
        exception.Value.Should().Be("Signal 11, Code 0");
    }

    [Fact]
    public void ToCocoaBreadcrumbData_EmptyDictionary_ReturnsNull()
    {
        var source = new Dictionary<string, string>();
        var result = source.ToCocoaBreadcrumbData();
        result.Should().BeNull();
    }

    [Fact]
    public void ToCocoaBreadcrumbData_RegularKeys_ConvertsToNSObject()
    {
        var source = new Dictionary<string, string>
        {
            { "url", "https://example.com" },
            { "method", "GET" }
        };

        var result = source.ToCocoaBreadcrumbData();

        result.Should().NotBeNull();
        result!.Count.Should().Be(2);
        result[(NSString)"url"].Should().Be(NSObject.FromObject("https://example.com"));
        result[(NSString)"method"].Should().Be(NSObject.FromObject("GET"));
    }

    [Fact]
    public void ToCocoaBreadcrumbData_RequestStartKey_ConvertsToNSDate()
    {
        var timestamp = DateTimeOffset.UtcNow;
        var unixMs = timestamp.ToUnixTimeMilliseconds();
        var source = new Dictionary<string, string>
        {
            { SentryHttpMessageHandler.RequestStartKey, unixMs.ToString("F0", CultureInfo.InvariantCulture) }
        };

        var result = source.ToCocoaBreadcrumbData();

        result.Should().NotBeNull();
        result!.Count.Should().Be(1);
        result[(NSString)SentryHttpMessageHandler.RequestStartKey].Should().BeOfType<NSDate>();
    }

    [Fact]
    public void ToCocoaBreadcrumbData_RequestStartKey_NonNumericValue_FallsBackToNSObject()
    {
        var source = new Dictionary<string, string>
        {
            { SentryHttpMessageHandler.RequestStartKey, "not-a-number" }
        };

        var result = source.ToCocoaBreadcrumbData();

        result.Should().NotBeNull();
        result!.Count.Should().Be(1);
        result[(NSString)SentryHttpMessageHandler.RequestStartKey].Should().Be(NSObject.FromObject("not-a-number"));
    }

    private static void AssertEqual(SentryEvent managed, CocoaSdk.SentryObjCEvent native)
    {
        native.ServerName.Should().Be(managed.ServerName, "Server Name");
        native.Dist.Should().Be(managed.Distribution, "Distribution");
        native.Logger.Should().Be(managed.Logger, "Logger");
        native.ReleaseName.Should().Be(managed.Release, "Release");
        native.Environment.Should().Be(managed.Environment, "Environment");
        native.Transaction.Should().Be(managed.TransactionName!, "Transaction");
        native.Level!.ToString().Should().Be(managed.Level.ToString(), "Level");

        native.Extra.Should().NotBeNull("No extras found");
        native.Extra.Count.Should().Be(1, "Extras should have 1 item");
        native.Extra!.Keys![0]!.Should().Be(new NSString(managed.Extra.Keys.First()), "Extras key should match");
        native.Extra!.Values![0]!.Should().Be(NSObject.FromObject(managed.Extra.Values.First()), "Extra value should match");

        // tags
        native.Tags.Should().NotBeNull("No tags found");
        native.Tags.Count.Should().Be(1, "Tags should have 1 item");
        native.Tags!.Keys![0]!.Should().Be(new NSString(managed.Tags.Keys.First()));
        native.Tags!.Values![0]!.Should().Be(new NSString(managed.Tags.Values.First()));

        // breadcrumbs
        native.Breadcrumbs.Should().NotBeNull("No breadcrumbs found");
        var nb = native.Breadcrumbs!.First();
        var mb = managed.Breadcrumbs!.First();
        nb.Message.Should().Be(mb.Message, "Breadcrumb message");
        nb.Type.Should().Be(mb.Type, "Breadcrumb type");

        // user
        native.User!.UserId.Should().Be(managed.User.Id, "UserId should match");
        native.User.Email.Should().Be(managed.User.Email, "Email should match");
        native.User.Username.Should().Be(managed.User.Username, "Username should match");
        native.User.IpAddress.Should().Be(managed.User.IpAddress, "IpAddress should match");

        // check contains because ios/android dotnet tend to move how this works from time to time
        managed.Exception!.ToString().Contains(native.Error!.Domain!).Should().BeTrue("Domain message should be included in dotnet exception");
    }
}
