#if ANDROID
using Sentry.Android;
using Sentry.Android.Callbacks;

namespace Sentry.Tests.Platforms.Android;

[Collection(nameof(SentrySdkCollection))]
public class AndroidScopeObserverTests
{
    [Fact]
    public void SetEnvironment_JavaSdkEnabled_SetsJavaScopeEnvironment()
    {
        using var javaOptions = new JavaSdk.Android.Core.SentryAndroidOptions { Dsn = ValidDsn };
        JavaSdk.Sentry.Init(javaOptions);
        try
        {
            var sut = new AndroidScopeObserver(new SentryOptions());

            sut.SetEnvironment("staging");

            string environment = null;
            using var callback = new ScopeCallback(scope => environment = scope.Environment);
            JavaSdk.Sentry.ConfigureScope(JavaSdk.ScopeType.Combined, callback);
            environment.Should().Be("staging");
        }
        finally
        {
            JavaSdk.Sentry.Close();
        }
    }
}
#endif
