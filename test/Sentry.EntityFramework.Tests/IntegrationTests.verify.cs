using Microsoft.Data.SqlClient;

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

    private static readonly Lazy<SqlInstance<TestDbContext>> SqlInstance = new(() => new(
        constructInstance: connection => new(connection, true),
        storage: Storage.FromSuffix<TestDbContext>(InstanceSuffix)));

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

        using (var database = await SqlInstance.Value.Build())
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

    [SkippableFact]
    public async Task MicrosoftSqlClient_LeavesQuerySpansToSqlClient()
    {
        Skip.If(!RuntimeInformation.IsOSPlatform(OSPlatform.Windows));

        var transport = new RecordingTransport();
        var options = new SentryOptions
        {
            TracesSampleRate = 1,
            Transport = transport,
            Dsn = ValidDsn
        };
        options.AddEntityFramework();
#if NETFRAMEWORK
        options.AddDiagnosticSourceIntegration();
#endif

        using var database = await SqlInstance.Value.Build();
        var connectionString = new SqlConnectionStringBuilder(database.Connection.ConnectionString)
        {
            Encrypt = SqlConnectionEncryptOption.Optional
        }.ConnectionString;

        using (var hub = new Hub(options))
        {
            var transaction = hub.StartTransaction("my transaction", "my operation");
            hub.ConfigureScope(scope => scope.Transaction = transaction);

            // No warm-up: on .NET Framework, SqlClient creates its listener only after the SDK has subscribed
            using (var context = new TestDbContext(new SqlConnection(connectionString), true))
            {
                context.TestTable.Add(new() { RequiredColumn = "Value" });
                await context.SaveChangesAsync();
                await context.TestTable.FirstAsync();
            }

            transaction.Finish();
        }
        options.DisableDbInterceptionIntegration();

        var spans = transport.Payloads.OfType<JsonSerializable>().Select(payload => payload.Source)
            .OfType<SentryTransaction>().Single().Spans;
        // Only SqlClient's spans carry an operation id
        spans.Where(span => span.Operation != "db.connection").Should()
            .OnlyContain(span => span.Operation == "db.query" && span.Data.ContainsKey("db.operation_id"));
        spans.Select(span => span.Description).Should()
            .ContainSingle(query => query != null && query.StartsWith("INSERT [dbo].[TestDatas]"))
            .And.ContainSingle(query => query != null && query.StartsWith("SELECT TOP (1)") && query.Contains("[dbo].[TestDatas]"));
    }
}
