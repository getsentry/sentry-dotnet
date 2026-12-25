#nullable enable
using System.Net.Http;

namespace Sentry.Tests;

/// <summary>
/// Spotlight also gets what sampling drops. What Sentry gets, the trace headers and the client reports must stay the
/// same as without Spotlight.
/// </summary>
public class SpotlightUnsampledTests
{
    private const string UpstreamBaggage =
        "sentry-trace_id=43365712692146d08ee11a729dfbcaca, sentry-public_key=d4d82fc1c2c4032a83f3a29aa3a3aff, " +
        "sentry-sampled=false, sentry-sample_rate=0.5, sentry-sample_rand=0.9";

    private class Fixture
    {
        private readonly RecordingTransport _sentry = new();
        private readonly List<string> _spotlight = new();
        private readonly List<(string Reason, string Category, int Quantity)> _discarded = new();

        public SentryOptions Options { get; }
        public IReadOnlyList<string> Spotlight => _spotlight;
        public IReadOnlyList<(string Reason, string Category, int Quantity)> Discarded => _discarded;
        public IEnumerable<string> SentryItemTypes =>
            _sentry.Envelopes.SelectMany(e => e.Items).Select(i => i.TryGetType() ?? "");

        public Fixture(bool enableSpotlight = true)
        {
            var recorder = Substitute.For<IClientReportRecorder>();
            recorder.When(r => r.RecordDiscardedEvent(Arg.Any<DiscardReason>(), Arg.Any<DataCategory>(), Arg.Any<int>()))
                .Do(call => _discarded.Add((call.Arg<DiscardReason>().ToString(), call.Arg<DataCategory>().ToString(), call.Arg<int>())));

            Options = new SentryOptions
            {
                Dsn = ValidDsn,
                EnableSpotlight = enableSpotlight,
                AutoSessionTracking = false,
                Transport = _sentry,
                RequestBodyCompressionLevel = CompressionLevel.NoCompression,
                ClientReportRecorder = recorder,
                CreateHttpMessageHandler = () => new CallbackHttpClientHandler(async request =>
                {
                    _spotlight.Add(await request.Content!.ReadAsStringAsync());
                })
            };
        }

        public Hub GetSut() => new(Options);
    }

    private static readonly SentryId TraceId = SentryId.Parse("43365712692146d08ee11a729dfbcaca");

    private static TransactionContext NewContext(bool? isSampled = null) =>
        new("GET /pets/1", "http.server", SpanId.Parse("1000000000000000"), traceId: TraceId, isSampled: isSampled,
            nameSource: TransactionNameSource.Url);

    private static void SetUpSampling(string sampling, SentryOptions options)
    {
        switch (sampling)
        {
            case "rate 0":
                options.TracesSampleRate = 0;
                break;
            case "sampler":
                options.TracesSampler = _ => 0;
                break;
            case "upstream":
                options.TracesSampleRate = 1;
                break;
        }
    }

    [Theory]
    [InlineData("rate 0")]
    [InlineData("no rate")]
    [InlineData("sampler")]
    [InlineData("upstream")]
    public async Task UnsampledTransaction_OnlySpotlightGetsIt(string sampling)
    {
        // Arrange
        var withoutSpotlight = await RunAsync(enableSpotlight: false);

        // Act
        var withSpotlight = await RunAsync(enableSpotlight: true);

        // Assert
        withoutSpotlight.Fixture.Spotlight.Should().BeEmpty();
        withSpotlight.Fixture.Spotlight.Should().ContainSingle()
            .Which.Should().Contain("\"type\":\"transaction\"").And.Contain("test-span");
        withSpotlight.Fixture.SentryItemTypes.Should().BeEmpty();

        withoutSpotlight.Fixture.Discarded.Should().NotBeEmpty();
        withSpotlight.Fixture.Discarded.Should().Equal(withoutSpotlight.Fixture.Discarded);
        withSpotlight.TraceHeader.Should().EndWith("-0").And.Be(withoutSpotlight.TraceHeader);
        withSpotlight.Baggage.Should().Be(withoutSpotlight.Baggage);
        return;

        async Task<(Fixture Fixture, string TraceHeader, string Baggage)> RunAsync(bool enableSpotlight)
        {
            var fixture = new Fixture(enableSpotlight);
            SetUpSampling(sampling, fixture.Options);
            using var hub = fixture.GetSut();
            var dsc = sampling == "upstream"
                ? BaggageHeader.TryParse(UpstreamBaggage)!.CreateDynamicSamplingContext()
                : null;

            var transaction = hub.StartTransaction(
                NewContext(sampling == "upstream" ? false : null), new Dictionary<string, object?>(), dsc);
            hub.ConfigureScope(scope => scope.Transaction = transaction);
            var traceHeader = hub.GetTraceHeader().ToString();
            var baggage = hub.GetBaggage().ToString();
            transaction.StartChild("test-span").StartChild("nested").Finish();
            transaction.Finish();
            await hub.FlushAsync(TimeSpan.FromSeconds(10));

            return (fixture, traceHeader, baggage);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UnsampledTransaction_Finished_StartsNewTrace(bool enableSpotlight)
    {
        // Arrange
        var fixture = new Fixture(enableSpotlight);
        using var hub = fixture.GetSut();
        var before = hub.GetTraceHeader().TraceId;

        // Act
        hub.StartTransaction(NewContext()).Finish();

        // Assert
        hub.GetTraceHeader().TraceId.Should().NotBe(before);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UnsampledTransaction_TooManySpans_ClientReportCountsAll(bool enableSpotlight)
    {
        // Arrange
        var fixture = new Fixture(enableSpotlight);
        using var hub = fixture.GetSut();
        var transaction = hub.StartTransaction(NewContext());

        // Act
        for (var i = 0; i < 1005; i++)
        {
            transaction.StartChild("span").Finish();
        }
        transaction.Finish();

        // Assert
        fixture.Discarded.Should().Contain(("sample_rate", "span", 1006));
    }

    [Fact]
    public void UnsampledTransaction_Backpressure_KeepsDiscardReason()
    {
        // Arrange
        var fixture = new Fixture { Options = { TracesSampleRate = 1 } };
        using var monitor = new BackpressureMonitor(null, new MockClock(DateTimeOffset.UtcNow), enablePeriodicHealthCheck: false);
        monitor.SetDownsampleLevel(10);
        var sampleRand = Substitute.For<ISampleRandHelper>();
        sampleRand.GenerateSampleRand(Arg.Any<string>()).Returns(0.9);
        using var hub = new Hub(fixture.Options, sampleRandHelper: sampleRand, backpressureMonitor: monitor);

        // Act
        hub.StartTransaction(NewContext()).Finish();

        // Assert
        fixture.Discarded.Should().Equal(("backpressure", "transaction", 1), ("backpressure", "span", 1));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnsampledTransaction_DroppedByHook_CountedOnce(bool hookThrows)
    {
        // Arrange
        var fixture = new Fixture();
        fixture.Options.SetBeforeSendTransaction(_ => hookThrows ? throw new Exception() : null);
        using var hub = fixture.GetSut();

        // Act
        hub.StartTransaction(NewContext()).Finish();
        await hub.FlushAsync(TimeSpan.FromSeconds(10));

        // Assert
        fixture.Spotlight.Should().BeEmpty();
        fixture.Discarded.Should().Equal(("sample_rate", "transaction", 1), ("sample_rate", "span", 1));
    }

    [Fact]
    public async Task UnsampledTransaction_ReplacedByHook_SentryDoesNotGetIt()
    {
        // Arrange
        var fixture = new Fixture();
        fixture.Options.SetBeforeSendTransaction(_ => new SentryTransaction("replaced", "test") { IsSampled = true });
        using var hub = fixture.GetSut();

        // Act
        hub.StartTransaction(NewContext()).Finish();
        await hub.FlushAsync(TimeSpan.FromSeconds(10));

        // Assert
        fixture.Spotlight.Should().ContainSingle().Which.Should().Contain("replaced");
        fixture.SentryItemTypes.Should().BeEmpty();
    }

    [Fact]
    public void UnsampledTransaction_ProfilingEnabled_StartsNoProfiler()
    {
        // Arrange
        var fixture = new Fixture { Options = { TracesSampler = _ => 0, ProfilesSampleRate = 1 } };
        fixture.Options.TransactionProfilerFactory = Substitute.For<ITransactionProfilerFactory>();
        using var hub = fixture.GetSut();

        // Act
        hub.StartTransaction(NewContext());

        // Assert
        fixture.Options.TransactionProfilerFactory.DidNotReceiveWithAnyArgs().Start(null!, CancellationToken.None);
    }

    [Theory]
    [InlineData(false, Instrumenter.Sentry)]
    [InlineData(true, Instrumenter.OpenTelemetry)]
    public void StartTransaction_NotRecordingForSpotlight_ReturnsUnsampledTransaction(bool enableSpotlight, Instrumenter instrumenter)
    {
        // Arrange
        var fixture = new Fixture(enableSpotlight) { Options = { Instrumenter = instrumenter } };
        using var hub = fixture.GetSut();

        // Act
        var transaction = hub.StartTransaction(NewContext());

        // Assert
        transaction.Should().BeOfType<UnsampledTransaction>();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnsampledError_OnlySpotlightGetsIt(bool droppedByHook)
    {
        // Arrange
        var fixture = new Fixture { Options = { SampleRate = float.Epsilon } };
        fixture.Options.SetBeforeSend(e => droppedByHook ? null : e);
        using var hub = fixture.GetSut();

        // Act
        var id = hub.CaptureException(new Exception("test-error"));
        await hub.FlushAsync(TimeSpan.FromSeconds(10));

        // Assert
        id.Should().Be(SentryId.Empty);
        fixture.SentryItemTypes.Should().BeEmpty();
        if (droppedByHook)
        {
            fixture.Spotlight.Should().BeEmpty();
            fixture.Discarded.Should().Equal(("before_send", "error", 1));
        }
        else
        {
            fixture.Spotlight.Should().ContainSingle().Which.Should().Contain("test-error");
            fixture.Discarded.Should().Equal(("sample_rate", "error", 1));
        }
    }
}
