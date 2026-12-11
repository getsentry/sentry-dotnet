namespace Sentry.Samples.Tvos;

[Register("AppDelegate")]
public class AppDelegate : UIApplicationDelegate
{
    public override bool FinishedLaunching(UIApplication application, NSDictionary? launchOptions)
    {
        // Init the Sentry SDK
        SentrySdk.Init(options =>
        {
#if !SENTRY_DSN_DEFINED_IN_ENV
            // You must specify a DSN. On Apple TV, this should be done in code here.
            // See https://docs.sentry.io/product/sentry-basics/dsn-explainer/
            options.Dsn = SamplesShared.Dsn;
#else
            // To make things easier for the SDK maintainers our samples check for a SENTRY_DSN environment variable
            // and write this (as a constant) into an EnvironmentVariables class. Generally, you won't want to do
            // this in your own apps though - you should set the DSN in code as above
            options.Dsn = EnvironmentVariables.Dsn;
#endif
            options.Debug = true;
            options.SampleRate = 1.0F;
            options.TracesSampleRate = 1.0;

            // The native Cocoa SDK options are available below. Profiling isn't available on tvOS.
            // https://docs.sentry.io/platforms/apple/guides/tvos/configuration/
            options.Native.EnableAppHangTracking = true;

            // tvOS apps can only write to their caches directory
            options.CacheDirectoryPath = Path.GetTempPath();

            options.SetBeforeSend(evt =>
            {
                if (evt.Exception?.Message.Contains("Something you don't care want logged?") ?? false)
                {
                    return null; // return null to filter out event
                }
                // or add additional data
                evt.SetTag("dotnet-tvOS-Native-Before", "Hello World");
                return evt;
            });

            options.OnCrashedLastRun = e =>
            {
                Console.WriteLine(e);
            };
        });

        return true;
    }
}
