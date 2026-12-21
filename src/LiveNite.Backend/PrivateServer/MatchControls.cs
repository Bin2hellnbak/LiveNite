using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.Versioning;
using LiveNite.Core;

namespace LiveNite.Backend.PrivateServer;

// The host creates a fresh set of local Windows events per game server. Requests
// auto-reset. Only the one-shot bus and event results stay latched for a round.
[SupportedOSPlatform("windows")]
internal sealed class MatchControls : IDisposable
{
    internal const string Variable = "LIVENITE_MATCH_CHANNEL";
    internal string Name { get; } = $@"Local\LiveNite.Match.{Guid.NewGuid():N}";
    internal enum Signal { Attached, Ready, Bus, BusDone, BusDenied, Event, EventDone, EventDenied, Request, Accepted, Denied }
    private readonly Dictionary<Signal, EventWaitHandle> events = [];
    private readonly HashSet<HostAction> pending = [];
    private readonly TimeSpan timeout;

    private readonly MemoryMappedFile mapping;
    private readonly MemoryMappedViewAccessor data;
    private MatchSetup setup;
    private HostAction? outstanding;
    private MatchRules? proposed;
    // The version in hundredths, so 8.51 is 851. The server writes it back once it knows it matches the game.
    private readonly int release;
    public int TimerState => data.ReadInt32(52);

    public MatchControls(int release, MatchSetup? setup = null, TimeSpan? delay = null, TimeSpan? timeout = null)
    {
        this.release = release;
        this.timeout = timeout ?? TimeSpan.FromSeconds(4);
        this.setup = setup ?? new();
        this.setup.Validate();
        if (this.setup.Playlist == MatchPlaylist.EventTeams && Versions.ForCode(release) is { Playlist: null, TeamPlaylist: false })
            throw new BackendException(BackendFailure.InvalidRequest, "This version does not have an event playlist.");
        mapping = MemoryMappedFile.CreateNew(Name + ".settings", 56);
        try
        {
            data = mapping.CreateViewAccessor();
            data.Write(0, release);
            data.Write(48, delay.HasValue ? (int)Math.Clamp(Math.Ceiling(delay.Value.TotalSeconds), 1, 86400) : 0);
            data.Write(4, (int)this.setup.Playlist);
            data.Write(8, this.setup.MinimumPlayers);
            WriteRules(this.setup.Rules ?? new());
            foreach (var signal in Enum.GetValues<Signal>())
            {
                var mode = signal is Signal.Bus or Signal.Event or Signal.Request ? EventResetMode.AutoReset : EventResetMode.ManualReset;
                events[signal] = new EventWaitHandle(false, mode, $"{Name}.{(int)signal}", out var created);
                if (!created) throw new IOException("Could not create a private match channel.");
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public bool Connected => events[Signal.Attached].WaitOne(0) && data.ReadInt32(44) == release;
    private bool Ready => Connected && events[Signal.Ready].WaitOne(0);

    public HostPanelStatus Snapshot(bool signedIn)
    {
        Settle();
        int capabilities = data.ReadInt32(40);
        bool? Option(int flag) => (capabilities & flag) == 0 ? null : (capabilities & (flag * 2)) != 0;
        return new(Connected, signedIn && Ready, Result(HostAction.StartBus), Result(HostAction.StartEvent),
            data.ReadInt32(32), data.ReadInt32(36), Option(1), Option(4),
            outstanding != null || pending.Count != 0, setup);
    }

    private void WriteRules(MatchRules rules)
    {
        rules.Validate();
        data.Write(12, rules.BusSeconds);
        data.Write(16, rules.StartingShield);
        data.Write(20, rules.Siphon);
        data.Write(24, (rules.InfiniteMaterials ? 1 : 0) | (rules.InfiniteAmmo ? 2 : 0) | (rules.NoStorm ? 4 : 0));
    }

    private bool? Settle()
    {
        if (outstanding == null) return null;
        bool accepted = events[Signal.Accepted].WaitOne(0);
        if (!accepted && !events[Signal.Denied].WaitOne(0)) return null;
        if (accepted && proposed != null) setup = setup with { Rules = proposed };
        if (accepted && outstanding == HostAction.RestartRound) pending.Clear();
        outstanding = null;
        proposed = null;
        return accepted;
    }

    private async Task<string> ExecuteAsync(HostAction action, MatchRules? rules, CancellationToken token)
    {
        if ((action == HostAction.ApplyRules) != (rules != null))
            throw new BackendException(BackendFailure.InvalidRequest, "Provide settings only when applying match rules.");
        if (rules != null) WriteRules(rules);
        data.Write(28, (int)action);
        events[Signal.Accepted].Reset();
        events[Signal.Denied].Reset();
        outstanding = action;
        proposed = rules;
        events[Signal.Request].Set();
        var timer = Stopwatch.StartNew();
        while (true)
        {
            if (Settle() is bool accepted)
            {
                if (!accepted)
                    throw new BackendException(BackendFailure.EventStateConflict,
                        action == HostAction.SkipShrink ? "Wait until a storm circle has formed."
                        : "This control is unavailable in the current match state.");
                return action switch
                {
                    HostAction.RestartRound => "The server requested a fresh round. Rejoin if you return to the lobby.",
                    HostAction.ClearBuilds => "The server queued removal of player-built structures.",
                    HostAction.ApplyRules => "The server applied the match rules. Starting shield applies on the next spawn.",
                    HostAction.ToggleGlider => "The server changed glider redeploy.",
                    HostAction.ToggleRespawn => "The server changed respawning.",
                    _ => "The server sent the storm command to the game."
                };
            }
            if (timer.Elapsed >= timeout || token.IsCancellationRequested)
            {
                if (!events[Signal.Request].WaitOne(0))
                    return "The server took the request. Waiting for confirmation.";
                outstanding = null;
                proposed = null;
                token.ThrowIfCancellationRequested();
                throw new BackendException(BackendFailure.EventUnavailable, "The server did not take the request. Try again.");
            }
            await Task.Delay(30).ConfigureAwait(false);
        }
    }

    private string? Result(HostAction action)
    {
        bool bus = action == HostAction.StartBus;
        if (events[bus ? Signal.BusDone : Signal.EventDone].WaitOne(0))
        {
            pending.Remove(action);
            return bus ? $"The server started the {setup.Rules?.BusSeconds ?? 10}-second countdown."
                : "The server sent the event start command.";
        }
        if (events[bus ? Signal.BusDenied : Signal.EventDenied].WaitOne(0))
            pending.Remove(action);
        return pending.Contains(action) ? "Waiting for the server to confirm the request." : null;
    }

    // LocalSessionHost serializes all operations, including snapshot reads and shutdown.
    public async Task<string> RunAsync(HostAction action, CancellationToken token, MatchRules? rules = null)
    {
        token.ThrowIfCancellationRequested();
        if (!Ready || !Enum.IsDefined(action))
            throw new BackendException(BackendFailure.EventUnavailable, "Join the match first and wait for the starting island.");
        Settle();
        Result(HostAction.StartBus);
        Result(HostAction.StartEvent);
        if (outstanding != null || pending.Count != 0)
            throw new BackendException(BackendFailure.EventStateConflict, "Wait for the previous command to finish.");
        if (action is not (HostAction.StartBus or HostAction.StartEvent))
            return await ExecuteAsync(action, rules, token).ConfigureAwait(false);
        if (rules != null)
            throw new BackendException(BackendFailure.InvalidRequest, "Apply match rules separately before starting the bus or event.");
        if (Result(action) != null)
            throw new BackendException(BackendFailure.EventStateConflict, "This action was already requested in this session.");

        bool bus = action == HostAction.StartBus;
        var request = events[bus ? Signal.Bus : Signal.Event];
        var done = events[bus ? Signal.BusDone : Signal.EventDone];
        var denied = events[bus ? Signal.BusDenied : Signal.EventDenied];
        denied.Reset();
        pending.Add(action);
        request.Set();
        var timer = Stopwatch.StartNew();
        while (!done.WaitOne(0) && !denied.WaitOne(0))
        {
            if (timer.Elapsed >= timeout || token.IsCancellationRequested)
            {
                // Only an unconsumed request may be withdrawn and retried.
                if (request.WaitOne(0))
                {
                    pending.Remove(action);
                    token.ThrowIfCancellationRequested();
                    throw new BackendException(BackendFailure.EventUnavailable, "The server did not take the request. Try again when the match is responding.");
                }
                return Result(action) ?? throw Rejected(bus);
            }
            await Task.Delay(30).ConfigureAwait(false);
        }
        return Result(action) ?? throw Rejected(bus);
    }

    private BackendException Rejected(bool bus) => new(BackendFailure.EventStateConflict, bus
        ? "The server could not start the countdown. Wait for the starting island and check the bus has not already left."
        : "The event is unavailable. Wait for the island to load and try again.");

    public void Dispose()
    {
        foreach (var handle in events.Values) handle.Dispose();
        data?.Dispose();
        mapping.Dispose();
    }
}
