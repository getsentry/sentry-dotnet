using Sentry.Internal.DiagnosticSource;

namespace Sentry.DiagnosticSource.Tests;

public class SentryDiagnosticSubscriberTests
{
    [Theory]
    [InlineData("SqlClientDiagnosticListener", true)]
    [InlineData("SomeOtherDiagnosticListener", false)]
    public void OnNext_Listener_FlagsOnlySqlClientListener(string listenerName, bool expectedSubscribed)
    {
        var options = new SentryOptions();
        var subscriber = new SentryDiagnosticSubscriber(Substitute.For<IHub>(), options);
        using var listener = new DiagnosticListener(listenerName);

        subscriber.OnNext(listener);

        options.SqlClientListenerSubscribed.Should().Be(expectedSubscribed);
    }
}
