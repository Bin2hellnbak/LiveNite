using LiveNite.Core;

namespace LiveNite.Backend;

public sealed class LocalSessionHost(BuildInspector inspector, IEnumerable<IGameRuntimeAdapter> adapters,
    Func<BuildProfile, IGameRuntimeAdapter>? forBuild = null)
    : IAsyncDisposable
{
    private readonly IGameRuntimeAdapter[] runtimes = adapters.ToArray();
    private IEnumerable<IGameRuntimeAdapter> Candidates(BuildProfile profile)
        => forBuild != null ? runtimes.Append(forBuild(profile)) : runtimes;

    private readonly SemaphoreSlim gate = new(1);
    private ActiveSession? active;
    private IGameRuntimeSession? pendingCleanup;
    private bool disposed;

    public async Task<BuildInspection> InspectAsync(string root, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(root))
        {
            throw new BackendException(BackendFailure.InvalidRequest, "Select a game build folder.");
        }

        return Assess(await inspector.InspectAsync(root, cancellationToken: cancellationToken).ConfigureAwait(false));
    }

    // Matches an existing file report to the configured runtimes without reading the disk again.
    public BuildInspection Assess(BuildReport files)
    {
        if (files.Profile is null)
        {
            return new BuildInspection(files, null, BuildReadiness.Unrecognized, []);
        }

        var stamp = BuildStamp.FromProfile(files.Profile);
        var matches = Candidates(files.Profile).Select(runtime => runtime.Descriptor)
            .Where(descriptor => descriptor.Build == stamp)
            .ToArray();
        var readiness = !files.LayoutMatched ? BuildReadiness.FilesInvalid
            : matches.Length == 0 ? BuildReadiness.RuntimeUnavailable : BuildReadiness.Ready;
        return new BuildInspection(files, stamp, readiness, matches);
    }

    public Task<RuntimeSnapshot> StartAsync(StartSessionRequest request, CancellationToken cancellationToken = default)
        => StartAsync(request, null, cancellationToken);

    public async Task<RuntimeSnapshot> StartAsync(
        StartSessionRequest request, IProgress<ScanProgress>? progress, CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (active is not null)
            {
                throw new BackendException(BackendFailure.SessionAlreadyActive, "End the current session first.");
            }
            await FinishCleanupAsync().ConfigureAwait(false);
            if (!Enum.IsDefined(request.Mode))
            {
                throw new BackendException(BackendFailure.InvalidRequest, "Select a supported session mode.");
            }
            var options = request.Options ?? new SessionOptions();
            options.Match?.Validate();

            if (request.Mode == SessionMode.JoinMatch
                && !(System.Net.IPAddress.TryParse(options.HostAddress, out var address)
                    && address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork
                    && address.ToString() == options.HostAddress))
            {
                throw new BackendException(BackendFailure.InvalidRequest, "Enter the host's IPv4 address, such as 192.168.1.20.");
            }
            if (options.ServerOnly && request.Mode != SessionMode.PrivateMatch)
            {
                throw new BackendException(BackendFailure.InvalidRequest, "Only a private match can run without Fortnite on this PC.");
            }
            if (options.EventAfter is { } delay && (delay < TimeSpan.Zero || delay > TimeSpan.FromDays(1)))
            {
                throw new BackendException(BackendFailure.InvalidRequest, "Schedule the event within the next 24 hours.");
            }

            var inspection = await InspectAsync(request.BuildRoot, cancellationToken).ConfigureAwait(false);
            if (inspection.Files.Profile is not { } profile || inspection.Build is not { } expected)
            {
                throw new BackendException(BackendFailure.UnknownBuild, "The client does not match a catalogued build.");
            }
            if (!inspection.Files.LayoutMatched)
            {
                throw new BackendException(BackendFailure.IntegrityFailure, "The build is missing expected game files.");
            }

            var candidates = Candidates(profile).Where(runtime => runtime.Descriptor.Build == expected
                && runtime.Descriptor.Modes.Contains(request.Mode)
                && (request.RuntimeId is null || runtime.Descriptor.Id == request.RuntimeId)).ToArray();
            if (candidates.Length == 0)
            {
                throw new BackendException(BackendFailure.RuntimeUnavailable, "No authorised runtime is configured for this build and session mode.");
            }
            if (candidates.Length != 1)
            {
                throw new BackendException(BackendFailure.RuntimeSelectionRequired, "Select which compatible runtime to use.");
            }

            var verified = await inspector.CheckForLaunchAsync(inspection.Files.Root,
                progress, cancellationToken).ConfigureAwait(false);
            if (!verified.CatalogVerified || verified.Profile is null || BuildStamp.FromProfile(verified.Profile) != expected)
            {
                throw new BackendException(BackendFailure.IntegrityFailure, "The client and every catalogued archive must pass verification.");
            }

            var start = new RuntimeStart(Guid.NewGuid(), verified.Root, expected, request.Mode) { Options = options };
            var runtime = await candidates[0].StartAsync(start, cancellationToken).ConfigureAwait(false);
            var session = new ActiveSession(start, profile.Event.Key, runtime);
            pendingCleanup = runtime;
            try
            {
                var initial = await RefreshAsync(session, cancellationToken).ConfigureAwait(false);
                active = session;
                pendingCleanup = null;
                return initial;
            }
            catch (Exception startupError)
            {
                try
                {
                    await FinishCleanupAsync().ConfigureAwait(false);
                }
                catch (Exception cleanupError)
                {
                    throw new AggregateException("The runtime handshake and cleanup both failed.", startupError, cleanupError);
                }
                throw;
            }
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<RuntimeSnapshot?> StatusAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            return active is null ? null : await RefreshAsync(active, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<JoinCheck> CheckJoinAsync(Guid sessionId, BuildStamp client, CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var session = GetSession(sessionId);
            var snapshot = await RefreshAsync(session, cancellationToken).ConfigureAwait(false);
            if (snapshot.Mode != SessionMode.PrivateMatch || snapshot.Phase is MatchPhase.Starting or MatchPhase.Ended)
            {
                return new JoinCheck(false, "This session is not ready for private connections.");
            }
            return snapshot.Build == client
                ? new JoinCheck(true, "The client matches the server build catalog.")
                : new JoinCheck(false, "The client and server build catalogs differ.");
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<EventReceipt> ApplyEventAsync(EventRequest request, CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var session = GetSession(request.SessionId);
            if (request.OperationId == Guid.Empty || !Enum.IsDefined(request.Action))
            {
                throw new BackendException(BackendFailure.InvalidRequest, "An operation ID and valid event action are required.");
            }

            if (!session.Commands.TryGetValue(request.OperationId, out var pending))
            {
                if (session.Commands.Count >= 4096)
                {
                    throw new BackendException(BackendFailure.OperationLimit, "This session has reached its event command limit.");
                }
                var snapshot = await RefreshAsync(session, cancellationToken).ConfigureAwait(false);
                pending = new PendingEvent(request, PrepareEvent(session, snapshot, request));
                session.Commands.Add(request.OperationId, pending);
            }
            else if (pending.Request != request)
            {
                throw new BackendException(BackendFailure.OperationConflict, "This operation ID is already bound to a different event command.");
            }

            if (pending.Receipt is not null)
            {
                return pending.Receipt;
            }

            var receipt = await session.Runtime.ApplyEventAsync(pending.Command, cancellationToken).ConfigureAwait(false);
            if (receipt.OperationId != request.OperationId || receipt.MatchId != pending.Command.MatchId)
            {
                throw new BackendException(BackendFailure.RuntimeProtocolError, "The runtime acknowledged a different event command.");
            }
            pending.Receipt = receipt;
            return receipt;
        }
        finally
        {
            gate.Release();
        }
    }

    // Local host UI only. Commands and settings are serialized with status reads and shutdown.
    public async Task<string> PressHostControlAsync(Guid sessionId, HostAction action, CancellationToken token = default, MatchRules? rules = null)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var session = GetSession(sessionId);
            if (!Enum.IsDefined(action) || session.Start.Mode == SessionMode.JoinMatch || session.Runtime is not IHostPanel panel)
                throw new BackendException(BackendFailure.EventUnavailable, "Only the local host can control this server.");
            return await panel.PressAsync(action, token, rules).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task StopAsync(Guid sessionId, CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var session = GetSession(sessionId);
            await session.Runtime.DisposeAsync().ConfigureAwait(false);
            active = null;
        }
        finally
        {
            gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (active is { } session)
            {
                await session.Runtime.DisposeAsync().ConfigureAwait(false);
                active = null;
            }
            await FinishCleanupAsync().ConfigureAwait(false);
            disposed = true;
        }
        finally
        {
            gate.Release();
        }
    }

    private async ValueTask FinishCleanupAsync()
    {
        if (pendingCleanup is { } runtime)
        {
            await runtime.DisposeAsync().ConfigureAwait(false);
            pendingCleanup = null;
        }
    }

    private ActiveSession GetSession(Guid sessionId)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (active is not { } session || session.Start.SessionId != sessionId)
        {
            throw new BackendException(BackendFailure.SessionNotFound, "That session is no longer active.");
        }
        return session;
    }

    private static RuntimeEventCommand PrepareEvent(ActiveSession session, RuntimeSnapshot snapshot, EventRequest request)
    {
        var state = snapshot.Events.SingleOrDefault(item => item.Key == request.Key);
        if (request.Key != session.EventKey || state is null)
        {
            throw new BackendException(BackendFailure.EventUnavailable, "The runtime has not exposed the catalogued event.");
        }
        if (snapshot.Phase != MatchPhase.InProgress || snapshot.MatchId is not { } matchId)
        {
            throw new BackendException(BackendFailure.EventStateConflict, "An active match is required.");
        }

        var control = request.Action == EventAction.Trigger ? EventControls.Trigger : EventControls.Reset;
        var permitted = request.Action == EventAction.Trigger
            ? state.Phase == EventPhase.Ready
            : state.Phase is EventPhase.Completed or EventPhase.Failed;
        if (!state.Controls.HasFlag(control) || !permitted)
        {
            throw new BackendException(BackendFailure.EventStateConflict, "The requested action is unavailable in the current event phase.");
        }
        if (request.AtMatchTime is { } time && (request.Action != EventAction.Trigger || time < snapshot.MatchTime))
        {
            throw new BackendException(BackendFailure.InvalidRequest, "Schedule triggers using the current or a future runtime match time.");
        }
        return new RuntimeEventCommand(request.SessionId, matchId, request.OperationId,
            request.Key, request.Action, request.AtMatchTime, state.Phase);
    }

    private static async Task<RuntimeSnapshot> RefreshAsync(ActiveSession session, CancellationToken cancellationToken)
    {
        var current = await session.Runtime.ReadAsync(cancellationToken).ConfigureAwait(false);
        var snapshot = current with { Events = current.Events.ToArray() };
        var start = session.Start;
        if (snapshot.SessionId != start.SessionId || snapshot.Build != start.Build || snapshot.Mode != start.Mode
            || snapshot.MatchTime < TimeSpan.Zero
            || snapshot.Phase == MatchPhase.InProgress && snapshot.MatchId.GetValueOrDefault() == Guid.Empty
            || snapshot.Events.Select(item => item.Key).Distinct(StringComparer.Ordinal).Count() != snapshot.Events.Count)
        {
            throw new BackendException(BackendFailure.RuntimeProtocolError, "The runtime reported an invalid session identity or state.");
        }
        if (session.LastSnapshot is { } last && (snapshot.Revision < last.Revision
            || (snapshot.MatchId == last.MatchId && snapshot.MatchTime < last.MatchTime)))
        {
            throw new BackendException(BackendFailure.RuntimeProtocolError, "The runtime match clock or revision went backwards.");
        }
        session.LastSnapshot = snapshot;
        return snapshot;
    }

    private sealed class ActiveSession(RuntimeStart start, string? eventKey, IGameRuntimeSession runtime)
    {
        public RuntimeStart Start { get; } = start;
        public string? EventKey { get; } = eventKey;
        public IGameRuntimeSession Runtime { get; } = runtime;
        public RuntimeSnapshot? LastSnapshot { get; set; }
        public Dictionary<Guid, PendingEvent> Commands { get; } = [];
    }

    private sealed class PendingEvent(EventRequest request, RuntimeEventCommand command)
    {
        public EventRequest Request { get; } = request;
        public RuntimeEventCommand Command { get; } = command;
        public EventReceipt? Receipt { get; set; }
    }
}
