var sampleRate = Environment.GetEnvironmentVariable("TEST_SAMPLE_RATE");
var spotlight = Environment.GetEnvironmentVariable("TEST_SPOTLIGHT");

using var sentry = Sentry.SentrySdk.Init(options =>
{
    if (sampleRate is not null)
    {
        var rate = float.Parse(sampleRate, System.Globalization.CultureInfo.InvariantCulture);
        options.SampleRate = rate > 0 ? rate : float.Epsilon; // The SDK rejects 0
        options.TracesSampleRate = rate;
    }
    if (bool.TryParse(spotlight, out var enabled))
    {
        options.EnableSpotlight = enabled;
    }
    else if (spotlight is not null)
    {
        options.EnableSpotlight = true;
        options.SpotlightUrl = spotlight;
    }
});

using var client = new HttpClient(new Sentry.SentryHttpMessageHandler());
var rounds = int.Parse(Environment.GetEnvironmentVariable("TEST_ROUNDS")!);
for (var round = 0; round < rounds; round++)
{
    if (round > 0)
    {
        await Task.Delay(1000);
    }

    var transaction = Sentry.SentrySdk.StartTransaction("test-span", "test");
    Sentry.SentrySdk.ConfigureScope(scope => scope.Transaction = transaction);
    Sentry.SentrySdk.CaptureException(new Exception($"test-error {round}"));
    Sentry.SentrySdk.Logger.LogInfo("test-log");
    Sentry.SentrySdk.Metrics.EmitCounter("test-metric", 1);
    using var response = await client.GetAsync(Environment.GetEnvironmentVariable("TEST_REQUEST_URL"));
    transaction.Finish();
    await Sentry.SentrySdk.FlushAsync(TimeSpan.FromSeconds(5));
}
