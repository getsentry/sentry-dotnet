using Hangfire;
using Hangfire.Common;
using Hangfire.InMemory;
using Hangfire.States;
using Hangfire.Storage;

namespace Sentry.Hangfire.Tests;

public class JobScopeTests : IDisposable
{
    private readonly ConcurrentQueue<string[]> _capturedBreadcrumbs = new();
    private readonly ConcurrentQueue<SentryId> _capturedTraceIds = new();
    private readonly ConcurrentQueue<string[]> _breadcrumbsWhenJobLeftProcessing = new();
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
                var scope = call.Arg<Scope>();
                _capturedBreadcrumbs.Enqueue(scope.Breadcrumbs.Select(b => b.Message!).ToArray());
                _capturedTraceIds.Enqueue(scope.PropagationContext.TraceId);
                return SentryId.Create();
            });
        _hub = new Hub(new SentryOptions { Dsn = ValidDsn, AutoSessionTracking = false }, sentryClient);

        var filters = new JobFilterCollection();
        SentryJobScopeCloser.AddTo(filters, new SentryServerFilter(_hub, Substitute.For<IDiagnosticLogger>()));
        filters.Add(new CaptureFailureFilter(_hub));
        filters.Add(new AutomaticRetryAttribute { Attempts = 1, DelaysInSeconds = [0] });
        filters.Add(new RecordBreadcrumbsWhenJobLeavesProcessingFilter(_hub, _breadcrumbsWhenJobLeftProcessing));
        _server = new BackgroundJobServer(new BackgroundJobServerOptions
        {
            WorkerCount = 1,
            SchedulePollingInterval = TimeSpan.FromMilliseconds(50),
            FilterProvider = new JobFilterProviderCollection(filters),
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

    [Fact]
    public async Task FailingJobs_EachAttemptCapturedInItsOwnTrace()
    {
        // Arrange
        var rootTraceId = _hub.ScopeManager.GetCurrent().Key.PropagationContext.TraceId;

        // Act
        await RunToFailure("first job");
        await RunToFailure("second job");

        // Assert
        _capturedTraceIds.Should().HaveCount(4).And.OnlyHaveUniqueItems().And.NotContain(rootTraceId);
    }

    [Fact]
    public async Task FailingJobs_FilterAddedLater_SeesJobsScopeWhenStateApplied()
    {
        // Act
        await RunToFailure("first job");
        await RunToFailure("second job");

        // Assert
        _breadcrumbsWhenJobLeftProcessing.Should().SatisfyRespectively(
            retried => retried.Should().Equal("first job", "first job failed"),
            failed => failed.Should().Equal("first job", "first job failed"),
            retried => retried.Should().Equal("second job", "second job failed"),
            failed => failed.Should().Equal("second job", "second job failed"));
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

    private class RecordBreadcrumbsWhenJobLeavesProcessingFilter(IHub hub, ConcurrentQueue<string[]> recorded)
        : IApplyStateFilter
    {
        public void OnStateApplied(ApplyStateContext context, IWriteOnlyTransaction transaction)
        {
            if (context.OldStateName == ProcessingState.StateName)
            {
                hub.ConfigureScope(scope => recorded.Enqueue(scope.Breadcrumbs.Select(b => b.Message!).ToArray()));
            }
        }

        public void OnStateUnapplied(ApplyStateContext context, IWriteOnlyTransaction transaction)
        {
        }
    }
}
