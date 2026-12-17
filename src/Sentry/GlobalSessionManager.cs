using Sentry.Extensibility;
using Sentry.Infrastructure;
using Sentry.Internal;
using Sentry.Internal.Extensions;

namespace Sentry;

// AKA client mode
internal class GlobalSessionManager : ISessionManager
{
    private const string PersistedSessionFileName = ".session";

    private readonly ISystemClock _clock;
    private readonly Func<string, PersistedSessionUpdate> _persistedSessionProvider;
    private readonly SentryOptions _options;
    private readonly Func<Scope?>? _getCurrentScope;

    private readonly string? _persistenceDirectoryPath;

    private readonly Lock _sessionLock = new();

    private SentrySession? _currentSession;
    private DateTimeOffset? _lastPauseTimestamp;

    // Internal for testing
    internal SentrySession? CurrentSession => _currentSession;

    public bool IsSessionActive => _currentSession is not null;

    public GlobalSessionManager(
        SentryOptions options,
        ISystemClock? clock = null,
        Func<string, PersistedSessionUpdate>? persistedSessionProvider = null,
        Func<Scope?>? getCurrentScope = null)
    {
        _options = options;
        _getCurrentScope = getCurrentScope;
        _clock = clock ?? SystemClock.Clock;
        _persistedSessionProvider = persistedSessionProvider
                                    ?? (filePath => Json.Load(_options.FileSystem, filePath, PersistedSessionUpdate.FromJson));

        // TODO: session file should really be process-isolated, but we
        // don't have a proper mechanism for that right now.
        _persistenceDirectoryPath = options.TryGetDsnSpecificCacheDirectoryPath();
    }

    private void PersistSession(SessionUpdate update, DateTimeOffset? pauseTimestamp = null, bool pendingUnhandled = false)
    {
        _options.LogDebug("Persisting session (SID: '{0}') to a file.", update.Id);

        if (string.IsNullOrWhiteSpace(_persistenceDirectoryPath))
        {
            _options.LogDebug("Persistence directory is not set, returning.");
            return;
        }

        if (_options.DisableFileWrite)
        {
            _options.LogInfo("File write has been disabled via the options. Skipping persisting session.");
            return;
        }

        try
        {
            _options.LogDebug("Creating persistence directory for session file at '{0}'.", _persistenceDirectoryPath);

            if (!_options.FileSystem.CreateDirectory(_persistenceDirectoryPath))
            {
                _options.LogError("Failed to create persistent directory for session file.");
                return;
            }

            var filePath = Path.Combine(_persistenceDirectoryPath, PersistedSessionFileName);

            var persistedSessionUpdate = new PersistedSessionUpdate(update, pauseTimestamp, pendingUnhandled);
            if (!_options.FileSystem.CreateFileForWriting(filePath, out var file))
            {
                _options.LogError("Failed to persist session file.");
                return;
            }

            try
            {
                using var writer = new Utf8JsonWriter(file);
                persistedSessionUpdate.WriteTo(writer, _options.DiagnosticLogger);
                writer.Flush();
            }
            finally
            {
                file.Dispose();
            }

            _options.LogDebug("Persisted session to a file '{0}'.", filePath);
        }
        catch (Exception ex)
        {
            _options.LogError(ex, "Failed to persist session on the file system.");
        }
    }

    private void DeletePersistedSession()
    {
        if (string.IsNullOrWhiteSpace(_persistenceDirectoryPath))
        {
            _options.LogDebug("Persistence directory is not set, not deleting any persisted session file.");
            return;
        }

        if (_options.DisableFileWrite)
        {
            _options.LogInfo("File write has been disabled via the options. Skipping deletion of persisted session files.");
            return;
        }

        var filePath = Path.Combine(_persistenceDirectoryPath, PersistedSessionFileName);
        try
        {
            // Try to log the contents of the session file before we delete it
            if (_options.DiagnosticLogger?.IsEnabled(SentryLevel.Debug) ?? false)
            {
                try
                {
                    var contents = _options.FileSystem.ReadAllTextFromFile(filePath);
                    _options.LogDebug("Deleting persisted session file with contents: '{0}'", contents);
                }
                catch (Exception ex)
                {
                    _options.LogError(ex, "Failed to read the contents of persisted session file '{0}'.", filePath);
                }
            }

            if (!_options.FileSystem.DeleteFile(filePath))
            {
                _options.LogError("Failed to delete persisted session file.");
                return;
            }

            _options.LogInfo("Deleted persisted session file '{0}'.", filePath);
        }
        catch (Exception ex)
        {
            _options.LogError(ex, "Failed to delete persisted session from the file system: '{0}'", filePath);
        }
    }

    public SessionUpdate? TryRecoverPersistedSession()
    {
        _options.LogDebug("Attempting to recover persisted session from file.");

        if (string.IsNullOrWhiteSpace(_persistenceDirectoryPath))
        {
            _options.LogDebug("Persistence directory is not set, returning.");
            return null;
        }

        var filePath = Path.Combine(_persistenceDirectoryPath, PersistedSessionFileName);
        if (!_options.FileSystem.FileExists(filePath))
        {
            _options.LogDebug("A persisted session file was not found at '{0}'.", filePath);
            return null;
        }

        try
        {
            var recoveredUpdate = _persistedSessionProvider(filePath);

            SessionEndStatus? status = null;
            try
            {
                status = _options.CrashedLastRun?.Invoke() switch
                {
                    // Native crash (if native SDK enabled):
                    // This takes priority - escalate to Crashed even if session had pending unhandled
                    true => SessionEndStatus.Crashed,
                    // Had unhandled exception but didn't crash:
                    _ when recoveredUpdate.PendingUnhandled => SessionEndStatus.Unhandled,
                    // Ended while on the background, healthy session:
                    _ when recoveredUpdate.PauseTimestamp is not null => SessionEndStatus.Exited,
                    // Possibly out of battery, killed by OS or user, solar flare:
                    _ => SessionEndStatus.Abnormal
                };
            }
            catch (Exception e)
            {
                _options.LogError(e, "Invoking CrashedLastRun failed.");
            }

            // Create a session update to end the recovered session
            var sessionUpdate = new SessionUpdate(
                recoveredUpdate.Update,
                // We're recovering an ongoing session, so this can never be initial
                false,
                // If the session was paused, then use that as timestamp, otherwise use current timestamp
                recoveredUpdate.PauseTimestamp ?? _clock.GetUtcNow(),
                // Increment sequence number
                recoveredUpdate.Update.SequenceNumber + 1,
                // If there's a callback for native crashes, check that first.
                status);

            _options.LogInfo("Recovered session: EndStatus: {0}. PauseTimestamp: {1}. PendingUnhandled: {2}",
                sessionUpdate.EndStatus,
                recoveredUpdate.PauseTimestamp,
                recoveredUpdate.PendingUnhandled);

            return sessionUpdate;
        }
        catch (Exception ex)
        {
            _options.LogError(ex, "Failed to recover persisted session from the file system '{0}'.", filePath);

            return null;
        }
        finally
        {
            DeletePersistedSession();
        }
    }

    public SessionUpdate? StartSession()
    {
        var defaults = _options.ScopeDefaults;
        var release = defaults.Release;
        if (string.IsNullOrWhiteSpace(release))
        {
            // Release health without release is just health (useless)
            _options.LogError("Failed to start a session because there is no release information.");

            return null;
        }

        var environment = defaults.GetEffectiveEnvironment(_getCurrentScope?.Invoke());
        var distinctId = _options.InstallationId;

        lock (_sessionLock)
        {
            // Create new session
            var session = new SentrySession(distinctId, release, environment);

            // Set new session and check whether we ended up overwriting an active one in the process
            var previousSession = _currentSession;
            _currentSession = session;
            if (previousSession is not null)
            {
                _options.LogWarning("Starting a new session while an existing one is still active.");

                // End previous session
                EndSession(previousSession, _clock.GetUtcNow(), SessionEndStatus.Exited);
            }

            _lastPauseTimestamp = null;

            _options.LogInfo("Started new session (SID: {0}; DID: {1}).", session.Id, session.DistinctId);

            var update = session.CreateUpdate(true, _clock.GetUtcNow());

            PersistSession(update);

            return update;
        }
    }

    private SessionUpdate EndSession(SentrySession session, DateTimeOffset timestamp, SessionEndStatus status)
    {
        // If we're ending as 'Exited' but he session has a pending 'Unhandled', end as 'Unhandled'
        if (status == SessionEndStatus.Exited && session.IsMarkedAsPendingUnhandled)
        {
            status = SessionEndStatus.Unhandled;
            _options.LogDebug("Session ended with pending 'Unhandled' (but not `Terminal`) exception.");
        }

        if (status == SessionEndStatus.Crashed)
        {
            // increments the errors count, as crashed sessions should report a count of 1 per:
            // https://develop.sentry.dev/sdk/sessions/#session-update-payload
            session.ReportError();
        }

        _options.LogInfo("Ended session (SID: {0}; DID: {1}) with status '{2}'.",
            session.Id, session.DistinctId, status);

        var update = session.CreateUpdate(false, timestamp, status);

        DeletePersistedSession();

        return update;
    }

    public SessionUpdate? EndSession(DateTimeOffset timestamp, SessionEndStatus status)
    {
        lock (_sessionLock)
        {
            var session = _currentSession;
            _currentSession = null;
            if (session is null)
            {
                _options.LogWarning("Failed to end session because there is none active.");
                return null;
            }

            _lastPauseTimestamp = null;

            return EndSession(session, timestamp, status);
        }
    }

    public SessionUpdate? EndSession(SessionEndStatus status) => EndSession(_clock.GetUtcNow(), status);

    public void PauseSession()
    {
        lock (_sessionLock)
        {
            if (_currentSession is not { } session)
            {
                _options.LogWarning("Attempted to pause a session, but a session has not been started.");
                return;
            }

            if (_lastPauseTimestamp is not null)
            {
                _options.LogDebug("Session (SID: {0}) is already paused.", session.Id);
                return;
            }

            _options.LogInfo("Pausing session (SID: {0}; DID: {1}).", session.Id, session.DistinctId);

            var now = _clock.GetUtcNow();
            _lastPauseTimestamp = now;
            PersistSession(session.CreateUpdate(false, now), now, session.IsMarkedAsPendingUnhandled);
        }
    }

    public IReadOnlyList<SessionUpdate> ResumeSession()
    {
        lock (_sessionLock)
        {
            if (_currentSession is not { } session)
            {
                _options.LogWarning("Attempted to resume a session, but a session has not been started.");
                return Array.Empty<SessionUpdate>();
            }

            // Ensure a session has been paused before
            if (_lastPauseTimestamp is not { } sessionPauseTimestamp)
            {
                _options.LogDebug("Attempted to resume a session, but the current session hasn't been paused.");
                return Array.Empty<SessionUpdate>();
            }

            _options.LogInfo("Resuming session (SID: {0}; DID: {1}).", session.Id, session.DistinctId);

            // Reset the pause timestamp since the session is about to be resumed
            _lastPauseTimestamp = null;

            // If the pause duration exceeded tracking interval, start a new session
            var now = _clock.GetUtcNow();
            var pauseDuration = (now - sessionPauseTimestamp).Duration();
            if (pauseDuration >= _options.AutoSessionTrackingInterval)
            {
                _options.LogDebug(
                    "Paused session has been paused for {0}, which is longer than the configured timeout. " +
                    "Starting a new session instead of resuming this one.",
                    pauseDuration);

                var updates = new List<SessionUpdate>(2);

                // End current session
                if (EndSession(sessionPauseTimestamp, SessionEndStatus.Exited) is { } endUpdate)
                {
                    updates.Add(endUpdate);
                }

                // Start a new session
                if (StartSession() is { } startUpdate)
                {
                    updates.Add(startUpdate);
                }

                return updates;
            }

            // A persisted pause timestamp would make a later kill in the foreground recover as 'Exited'
            PersistSession(session.CreateUpdate(false, now), pendingUnhandled: session.IsMarkedAsPendingUnhandled);

            _options.LogInfo("Resumed session (SID: {0}; DID: {1}) after being paused for {2}.",
                session.Id, session.DistinctId, pauseDuration);

            return Array.Empty<SessionUpdate>();
        }
    }

    public SessionUpdate? ReportError()
    {
        lock (_sessionLock)
        {
            if (_currentSession is not { } session)
            {
                _options.LogDebug("There is no session active. Skipping updating the session as errored. " +
                                  "Consider setting 'AutoSessionTracking = true' to enable Release Health and crash free rate.");
                return null;
            }

            session.ReportError();

            // If we already have at least one error reported, the session update is pointless, so don't return anything.
            if (session.ErrorCount > 1)
            {
                _options.LogDebug("Reported an error on a session that already contains errors. Not creating an update.");
                return null;
            }

            var update = session.CreateUpdate(false, _clock.GetUtcNow());
            PersistSession(update, _lastPauseTimestamp, session.IsMarkedAsPendingUnhandled);
            return update;
        }
    }

    public void MarkSessionAsUnhandled()
    {
        lock (_sessionLock)
        {
            if (_currentSession is not { } session)
            {
                _options.LogDebug("There is no session active. Skipping marking session as unhandled.");
                return;
            }

            if (session.IsMarkedAsPendingUnhandled)
            {
                return;
            }

            session.MarkUnhandledException();

            var sessionUpdate = session.CreateUpdate(false, _clock.GetUtcNow());
            PersistSession(sessionUpdate, _lastPauseTimestamp, pendingUnhandled: true);
        }
    }
}
