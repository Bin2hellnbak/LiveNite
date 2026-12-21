using System.Security.Cryptography;
using System.Text.Json;
using LiveNite.Core;

namespace LiveNite.Backend;

public sealed record BuildStamp(BuildIdentity Identity, string CatalogSha256)
{
    public static BuildStamp FromProfile(BuildProfile profile)
    {
        static string NormalizePath(string path) => path.Replace('\\', '/').ToUpperInvariant();

        var files = profile.Files
            .Select(file => new { Path = NormalizePath(file.Path), file.Bytes, Sha256 = file.Sha256.ToUpperInvariant() })
            .OrderBy(file => file.Path, StringComparer.Ordinal)
            .ToArray();
        var canonical = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Format = 1,
            profile.Identity.Version,
            profile.Identity.Changelist,
            Client = NormalizePath(profile.ClientPath),
            Files = files
        });
        return new BuildStamp(profile.Identity, Convert.ToHexStringLower(SHA256.HashData(canonical)));
    }
}

public enum SessionMode { Standalone, PrivateMatch, JoinMatch }
public enum MatchPhase { Starting, Waiting, InProgress, Ended }
public enum EventPhase { Ready, Scheduled, Running, Completed, Failed }
public enum EventAction { Trigger, Reset }
// Values 2–11 are part of the local server protocol in LiveNiteChannel.h.
public enum HostAction
{
    StartBus = 0, StartEvent = 1, StartZone = 2, PauseZone = 3, SkipZone = 4,
    StartShrink = 5, SkipShrink = 6, ClearBuilds = 7, RestartRound = 8,
    ApplyRules = 9, ToggleGlider = 10, ToggleRespawn = 11
}

public enum MatchPlaylist { Solo, Duos, Squads, EventTeams }
public sealed record MatchRules(int BusSeconds = 10, int StartingShield = 0, int Siphon = 0,
    bool InfiniteMaterials = false, bool InfiniteAmmo = false, bool NoStorm = false)
{
    internal void Validate()
    {
        if (BusSeconds is < 1 or > 120 || StartingShield is < 0 or > 100 || Siphon is < 0 or > 200)
            throw new BackendException(BackendFailure.InvalidRequest, "Check the countdown, shield and siphon amounts.");
    }
}

public sealed record MatchSetup(MatchPlaylist Playlist = MatchPlaylist.Solo, int MinimumPlayers = 1, MatchRules? Rules = null)
{
    internal void Validate()
    {
        if (!Enum.IsDefined(Playlist) || MinimumPlayers is < 1 or > 100)
            throw new BackendException(BackendFailure.InvalidRequest, "Select a playlist and 1–100 players.");
        Rules?.Validate();
    }
}

public sealed record HostPanelStatus(bool Connected, bool Ready,
    string? BusResult = null, string? EventResult = null,
    int Players = 0, int GamePhase = 0,
    bool? Glider = null, bool? Respawn = null, bool Pending = false,
    MatchSetup? Setup = null);

internal interface IHostPanel
{
    Task<string> PressAsync(HostAction action, CancellationToken token, MatchRules? rules);
}

[Flags]
public enum EventControls { None = 0, Trigger = 1, Reset = 2 }

public sealed record RuntimeDescriptor(string Id, BuildStamp Build, IReadOnlyList<SessionMode> Modes);
public sealed record RuntimeStart(Guid SessionId, string BuildRoot, BuildStamp Build, SessionMode Mode)
{
    public SessionOptions Options { get; init; } = new();
}
public sealed record SessionOptions(
    string? PlayerName = null, string? HostAddress = null, TimeSpan? EventAfter = null, MatchSetup? Match = null)
{
    // Host a private match without opening Fortnite on this PC.
    public bool ServerOnly { get; init; }
    // When joining: the playlist the host chose, if their announcement said. The lobby selects the same one.
    public MatchPlaylist? HostPlaylist { get; init; }
}
public sealed record RuntimeEventState(string Key, EventPhase Phase, EventControls Controls, string? Stage = null);

public sealed record RuntimeSnapshot(
    Guid SessionId,
    BuildStamp Build,
    SessionMode Mode,
    MatchPhase Phase,
    Guid? MatchId,
    TimeSpan MatchTime,
    ulong Revision,
    IReadOnlyList<RuntimeEventState> Events)
{
    // What the runtime is doing, or why it ended.
    public string? Detail { get; init; }
    public HostPanelStatus? HostPanel { get; init; }
    // True until this PC's game has signed in, or until the server is open when it runs alone.
    public bool Loading { get; init; }
    public bool ServerOnly { get; init; }
}

public sealed record EventRequest(
    Guid SessionId, Guid OperationId, string Key, EventAction Action, TimeSpan? AtMatchTime = null);

public sealed record RuntimeEventCommand(
    Guid SessionId, Guid MatchId, Guid OperationId, string Key, EventAction Action,
    TimeSpan? AtMatchTime, EventPhase ExpectedPhase);

public sealed record EventReceipt(Guid OperationId, Guid MatchId, ulong AcceptedAtRevision);

public interface IGameRuntimeAdapter
{
    RuntimeDescriptor Descriptor { get; }
    Task<IGameRuntimeSession> StartAsync(RuntimeStart start, CancellationToken cancellationToken);
}

public interface IGameRuntimeSession : IAsyncDisposable
{
    // Report only engine-owned state. Revisions are monotonic throughout a session.
    Task<RuntimeSnapshot> ReadAsync(CancellationToken cancellationToken);

    // Atomically check match ID and event phase, and deduplicate by operation ID before changing engine state.
    // A scheduled trigger uses the engine's match clock and the original event sequence.
    Task<EventReceipt> ApplyEventAsync(RuntimeEventCommand command, CancellationToken cancellationToken);
}

public enum BuildReadiness { Unrecognized, FilesInvalid, RuntimeUnavailable, Ready }

public sealed record BuildInspection(
    BuildReport Files, BuildStamp? Build, BuildReadiness Readiness, IReadOnlyList<RuntimeDescriptor> Runtimes);

public sealed record StartSessionRequest(
    string BuildRoot, SessionMode Mode, string? RuntimeId = null, SessionOptions? Options = null);
public sealed record JoinCheck(bool Compatible, string Reason);

public enum BackendFailure
{
    InvalidRequest, UnknownBuild, IntegrityFailure, RuntimeUnavailable, RuntimeSelectionRequired,
    SessionAlreadyActive, SessionNotFound, RuntimeProtocolError, EventUnavailable,
    EventStateConflict, OperationConflict, OperationLimit
}

public sealed class BackendException(BackendFailure failure, string message) : InvalidOperationException(message)
{
    public BackendFailure Failure { get; } = failure;
}
