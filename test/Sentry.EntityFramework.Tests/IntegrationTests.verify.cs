namespace Sentry.EntityFramework.Tests;

[Collection("Sequential")]
public class IntegrationTests
{
    // needs to be a variable to stop EF from inlining it as a constant
    private static string shouldNotAppearInPayload = "SHOULD NOT APPEAR IN PAYLOAD";

    private const string InstanceSuffix =
#if NETFRAMEWORK
        "Net4";
#elif NET8_0
        "Net8";
#elif NET9_0
        "Net9";
#elif NET10_0
        "Net10";
#elif NET11_0
        "Net11";
#else
#error Needs a version specific name to prevent the tests from tripping over one another when running in parallel
#endif

    [SkippableFact]
    public async Task Simple()
    {
        Skip.If(!RuntimeInformation.IsOSPlatform(OSPlatform.Windows));

        var transport = new RecordingTransport();
        var options = new SentryOptions
        {
            AttachStacktrace = false,
            TracesSampleRate = 1,
            Transport = transport,
            Dsn = ValidDsn,
            DiagnosticLevel = SentryLevel.Debug,
            Release = "test-release"
        };

        options.AddEntityFramework();

        var sqlInstance = new SqlInstance<TestDbContext>(
            constructInstance: connection => new(connection, true),
            storage: Storage.FromSuffix<TestDbContext>(InstanceSuffix));

        using (var database = await sqlInstance.Build())
        {
            // forcing a query means EF performs it startup version checks against sql.
            // so we dont include that noise in assert
            await database.Context.TestTable.ToListAsync();

            using (var hub = new Hub(options))
            {
                var transaction = hub.StartTransaction("my transaction", "my operation");
                hub.ConfigureScope(scope => scope.Transaction = transaction);
                hub.CaptureException(new("my exception"));
                await database.AddData(
                    new TestDbContext.TestData
                    {
                        Id = 1,
                        AColumn = shouldNotAppearInPayload,
                        RequiredColumn = "Value"
                    });
                await database.Context.TestTable
                    .FirstAsync(_ => _.AColumn == shouldNotAppearInPayload);
                transaction.Finish();
            }
        }

        var result = await Verify(transport.Payloads)
            .IgnoreStandardSentryMembers()
            .UniqueForRuntime();
        Assert.DoesNotContain(shouldNotAppearInPayload, result.Text);
        options.DisableDbInterceptionIntegration();
    }
}
