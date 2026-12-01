using Hangfire;
using Hangfire.Common;
using Hangfire.InMemory;
using Hangfire.States;

namespace Sentry.Hangfire.Tests;

public class JobScopeTests : IDisposable
{
    private readonly ConcurrentQueue<string[]> _capturedBreadcrumbs = new();
    private readonly Hub _hub;
    private readonly InMemoryStorage _storage = new();
    private readonly BackgroundJobServer _server;
    private readonly BackgroundJobClient _client;

    public JobScopeTests()
    {
        var sentryClient = Substitute.For<ISentryClient>();
        sentryClient.IsEnabled.Returns(true);
        sentryClient.CaptureEvent(Arg.Any<SentryEvent>(), Arg.Any<Scope>(), Arg.Any<SentryHint>())
            .Returns(call =>
            {
                _capturedBreadcrumbs.Enqueue(call.Arg<Scope>().Breadcrumbs.Select(b => b.Message!).ToArray());
                return SentryId.Create();
            });
        _hub = new Hub(new SentryOptions { Dsn = ValidDsn, AutoSessionTracking = false }, sentryClient);

        var filters = new JobFilterCollection
        {
            new SentryServerFilter(_hub, Substitute.For<IDiagnosticLogger>()),
            new CaptureFailureFilter(_hub),
            new AutomaticRetryAttribute { Attempts = 1, DelaysInSeconds = [0] }
        };
        _server = new BackgroundJobServer(new BackgroundJobServerOptions
        {
            WorkerCount = 1,
            SchedulePollingInterval = TimeSpan.FromMilliseconds(50),
            FilterProvider = filters,
            Activator = new FailingJobActivator(_hub)
        }, _storage);
        _client = new BackgroundJobClient(_storage, new JobFilterCollection());
    }

    [Fact]
    public async Task FailingJobs_EachAttemptCapturedWithOnlyItsOwnBreadcrumbs()
    {
        // Act
        await RunToFailure("first job");
        await RunToFailure("second job");

        // Assert
        _capturedBreadcrumbs.Should().SatisfyRespectively(
            retried => retried.Should().Equal("first job"),
            failed => failed.Should().Equal("first job"),
            retried => retried.Should().Equal("second job"),
            failed => failed.Should().Equal("second job"));
        _hub.ScopeManager.GetCurrent().Key.Breadcrumbs.Should().BeEmpty();
    }

    private async Task RunToFailure(string breadcrumb)
    {
        var jobId = _client.Enqueue<FailingJob>(job => job.Run(breadcrumb));
        var monitoringApi = _storage.GetMonitoringApi();
        var timeout = DateTime.UtcNow.AddSeconds(10);
        while (monitoringApi.JobDetails(jobId).History[0].StateName != FailedState.StateName)
        {
            if (DateTime.UtcNow > timeout)
            {
                throw new TimeoutException($"Job '{jobId}' didn't fail in time.");
            }

            await Task.Delay(50);
        }
    }

    public void Dispose()
    {
        _server.Dispose();
        _storage.Dispose();
        _hub.Dispose();
    }

    public class FailingJob(IHub hub)
    {
        public void Run(string breadcrumb)
        {
            hub.AddBreadcrumb(breadcrumb);
            throw new InvalidOperationException(breadcrumb + " failed");
        }
    }

    private class FailingJobActivator(IHub hub) : JobActivator
    {
        public override object ActivateJob(Type jobType) => new FailingJob(hub);
    }

    // Stands in for a logging integration capturing the failure that Hangfire logs while electing the next state
    private class CaptureFailureFilter : JobFilterAttribute, IElectStateFilter
    {
        private readonly IHub _hub;

        // Runs before AutomaticRetryAttribute (Order 20) replaces the failed state with a scheduled retry
        public CaptureFailureFilter(IHub hub)
        {
            _hub = hub;
            Order = 0;
        }

        public void OnStateElection(ElectStateContext context)
        {
            if (context.CandidateState is FailedState failed)
            {
                _hub.CaptureException(failed.Exception);
            }
        }
    }
}
