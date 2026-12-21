using System.ComponentModel;
using System.Runtime.Versioning;
using LiveNite.Core;

namespace LiveNite.Backend.PrivateServer;

public sealed record PrivateServerPorts(int Login = 3551, int Chat = 80, int Game = 7777);

// Runs a verified game client against a backend server and game server on this PC.
// The launch sequence follows Reboot Launcher.
[SupportedOSPlatform("windows")]
public sealed class PrivateServerAdapter(RuntimeComponentStore components, BuildProfile profile, PrivateServerPorts? ports = null)
    : IGameRuntimeAdapter
{
    private readonly PrivateServerPorts ports = ports ?? new();

    public RuntimeDescriptor Descriptor { get; } = new("private-server", BuildStamp.FromProfile(profile),
        [SessionMode.Standalone, SessionMode.PrivateMatch, SessionMode.JoinMatch]);

    public async Task<IGameRuntimeSession> StartAsync(RuntimeStart start, CancellationToken cancellationToken)
    {
        await components.VerifyAsync(start.Mode, cancellationToken).ConfigureAwait(false);
        RequireFreePort(ports.Login, LoginServer.TcpPortOpen);
        RequireFreePort(ports.Chat, LoginServer.TcpPortOpen);
        if (start.Mode != SessionMode.JoinMatch)
        {
            RequireFreePort(ports.Game, LoginServer.UdpPortOpen);
        }
        return new PrivateServerSession(start, components, profile, ports);
    }

    // Another program owns the port. Report it and leave that program alone.
    private static void RequireFreePort(int port, Func<int, bool> isOpen)
    {
        if (isOpen(port))
        {
            throw new BackendException(BackendFailure.RuntimeUnavailable,
                $"Port {port} is in use by another program. Close it, then start the session again.");
        }
    }
}

[SupportedOSPlatform("windows")]
internal sealed class PrivateServerSession : IGameRuntimeSession, IHostPanel
{
    private static readonly TimeSpan LoginServerLimit = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan SignInLimit = TimeSpan.FromMinutes(6);
    private static readonly TimeSpan MapLimit = TimeSpan.FromMinutes(6);
    private static readonly string[] SignInFailures =
        ["port 3551 failed: Connection refused", "Unable to login to Fortnite servers", "UOnlineAccountCommon::ForceLogout"];
    private static readonly string[] Crashes =
        ["LogWindows:Error: Fatal error!", "Pak chunk signature verification failed!", "when 0 bytes remain"];

    private readonly string lockers = Path.Combine(Path.GetTempPath(), $"LiveNite-{Guid.NewGuid():N}.locker");
    private string calendar => lockers + ".calendar";
    private readonly RuntimeStart start;
    private readonly RuntimeComponentStore components;
    private readonly BuildProfile profile;
    private readonly VersionInfo version;
    private readonly PrivateServerPorts ports;
    // The event's timer, kept by Fortnite's calendar or by the game server (see VersionInfo.TimerFromCalendar).
    private readonly DateTimeOffset? calendarTime;
    private readonly TimeSpan? serverTimer;
    private readonly CancellationTokenSource stopping = new();
    private readonly ProcessGroup group = new();
    private readonly List<GroupProcess> processes = [];
    private readonly StreamWriter log;
    private readonly string logPath;
    private readonly SeasonXDiagnostics? diagnostics;
    private readonly Lock stateLock = new();
    private readonly Task launch;
    private readonly DateTime startedAt = DateTime.UtcNow;
    private ServerDesktop? serverDesktop;
    private Task windows = Task.CompletedTask;
    private LockerSync? locker;
    private Task lockerWatch = Task.CompletedTask;
    private readonly MatchControls? controls;
    private HostPanelStatus? panel;
    private volatile bool iceStormError;
    private const string IceStormWarning = "Ice Storm could not find a required map object. Playback may have failed.";
    internal static bool MissingIceStormActor(string line) =>
        line.Contains("BP_MooneyScripting") && line.Contains("GetAllActorsOfClass") && line.Contains("of length 0");
    // Set once this PC's game has signed in, or once the server is open when it runs alone.
    private bool acceptsCommands;
    private MatchPhase phase = MatchPhase.Starting;
    private string detail = "Starting the backend server";
    private ulong revision;
    private bool disposed;

    public PrivateServerSession(RuntimeStart start, RuntimeComponentStore components, BuildProfile profile, PrivateServerPorts ports)
    {
        this.start = start;
        this.components = components;
        this.profile = profile;
        version = Versions.For(profile.Identity);
        this.ports = ports;
        if (start.Mode != SessionMode.JoinMatch)
        {
            if (version.TimerFromCalendar) calendarTime = DateTimeOffset.UtcNow + start.Options.EventAfter;
            else if (version.Key != null) serverTimer = start.Options.EventAfter;
            controls = new MatchControls(LegacyBuilds.Code(profile.Identity.Version), start.Options.Match, serverTimer);
        }
        var logs = Directory.CreateDirectory(Path.Combine(components.DataDirectory, "Logs"));
        logPath = Path.Combine(logs.FullName, $"session-{DateTime.Now:yyyyMMdd-HHmmss}-{start.SessionId:N}.log");
        log = new StreamWriter(logPath);
        Write("session", $"Fortnite {profile.Identity.Version} {profile.Identity.BuildLabel}, {start.Mode}{(start.Options.ServerOnly ? ", server only" : "")}");
        new SessionLogs(components.DataDirectory).RemoveOld();
        if (profile.Identity == RecordedCatalog.SeasonX)
            diagnostics = new(Path.Combine(logs.FullName, $"compatibility-{DateTime.Now:yyyyMMdd-HHmmss}.txt"), start.Mode);
        launch = Task.Run(LaunchAsync);
    }

    public Task<RuntimeSnapshot> ReadAsync(CancellationToken cancellationToken)
    {
        diagnostics?.SampleLauncher();
        // The calendar time is known. Whether the engine has played the sequence is not, so this never claims it ran.
        RuntimeEventState[] events = calendarTime is { } time && profile.Event.Key is { } key
            ? [new(key, EventPhase.Scheduled, EventControls.None, $"Calendar set for {time.ToLocalTime():t}")]
            : [];
        if (serverTimer is { } delay && controls != null)
        {
            var stage = controls.TimerState switch
            {
                1 => $"Timer running · {delay.TotalMinutes:g} min from first join",
                2 => $"{profile.Event.Name} requested",
                3 => "Timer expired before the event was ready. Start it manually.",
                _ => $"Timer starts when a player joins · {delay.TotalMinutes:g} min"
            };
            events = [new(profile.Event.Key!, EventPhase.Scheduled, EventControls.None, stage)];
        }
        var warning = diagnostics?.Warning;
        lock (stateLock)
        {
            var status = controls?.Snapshot(acceptsCommands && phase != MatchPhase.Ended);
            if (iceStormError && status?.EventResult != null)
                status = status with { EventResult = IceStormWarning };
            if (status != panel)
            {
                panel = status;
                revision++;
            }
            return Task.FromResult(new RuntimeSnapshot(start.SessionId, start.Build, start.Mode, phase, null,
                TimeSpan.Zero, revision, events) { Detail = warning == null || phase == MatchPhase.Ended ? detail : warning, HostPanel = panel,
                Loading = !acceptsCommands && phase != MatchPhase.Ended, ServerOnly = start.Options.ServerOnly });
        }
    }

    public Task<EventReceipt> ApplyEventAsync(RuntimeEventCommand command, CancellationToken cancellationToken)
        => throw new BackendException(BackendFailure.EventUnavailable,
            "Calendar timing is fixed at startup. Use the controls in the Play tab to start the event yourself.");

    public async Task<string> PressAsync(HostAction action, CancellationToken token, MatchRules? rules)
    {
        lock (stateLock)
        {
            if (disposed || phase is MatchPhase.Starting or MatchPhase.Ended || controls == null || !acceptsCommands)
                throw new BackendException(BackendFailure.EventUnavailable, start.Options.ServerOnly ? "Wait until the server is running." : "Wait until the game has signed in.");
        }
        // 5.41: set the Cube's time a few seconds ahead. The server then has every game read the calendar again.
        bool cube = action == HostAction.StartEvent && version.FromCalendar;
        if (cube)
            File.WriteAllText(calendar, DateTime.UtcNow.AddSeconds(10).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture));
        try
        {
            var result = await controls.RunAsync(action, token, rules).ConfigureAwait(false);
            if (action == HostAction.RestartRound) iceStormError = false;
            if (action == HostAction.StartEvent && iceStormError)
                throw new BackendException(BackendFailure.EventUnavailable, IceStormWarning);
            Write("controls", $"{action} - {result}");
            return result;
        }
        catch (BackendException error)
        {
            if (cube) File.Delete(calendar);
            Write("controls", $"{action} - {error.Message}");
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        lock (stateLock)
        {
            if (disposed)
            {
                return;
            }
            disposed = true;
        }
        await stopping.CancelAsync().ConfigureAwait(false);
        group.Dispose();
        await launch.ConfigureAwait(false);
        await windows.ConfigureAwait(false);
        controls?.Dispose();
        await Task.WhenAny(Task.WhenAll(processes.Select(process => process.Exited)), Task.Delay(5000)).ConfigureAwait(false);
        serverDesktop?.Dispose();
        // Read once more now that the server can no longer write, so a last-second change is kept.
        await lockerWatch.ConfigureAwait(false);
        SaveLocker();
        try { File.Delete(lockers); File.Delete(lockers + ".tmp"); File.Delete(lockers + ".owned"); File.Delete(lockers + ".owned.tmp"); File.Delete(calendar); }
        catch (IOException) { Write("lobby", "Locker cleanup deferred."); }
        catch (UnauthorizedAccessException) { Write("lobby", "Locker cleanup unavailable."); }
        if (start.Mode != SessionMode.JoinMatch)
        {
            CollectServerLogs();
        }
        WriteReport();
        foreach (var process in processes)
        {
            process.Dispose();
        }
        lock (log)
        {
            diagnostics?.Dispose();
            log.Dispose();
        }
        stopping.Dispose();
    }

    // The playlist the lobby lists and selects: the one this PC's server runs, or the host's when joining,
    // if their announcement said which.
    private string? LobbyPlaylist => start.Mode == SessionMode.JoinMatch
        ? start.Options.HostPlaylist is { } hosts ? ServerPlaylist.For(LegacyBuilds.Code(profile.Identity.Version), hosts) : null
        : ServerPlaylist.For(LegacyBuilds.Code(profile.Identity.Version), start.Options.Match?.Playlist ?? MatchPlaylist.Solo);

    private async Task LaunchAsync()
    {
        try
        {
            bool joining = start.Mode == SessionMode.JoinMatch;
            var address = joining ? start.Options.HostAddress! : "127.0.0.1";
            var executable = components.PathOf(RuntimeComponent.LoginServer)!;
            LoginServer.Prepare(executable, address, ports.Game, calendarTime, components.Settings.HideQuestObjects,
                version.FromCalendar, LobbyPlaylist);
            locker = new(new LockerStore(components.DataDirectory), Path.Combine(Path.GetDirectoryName(executable)!, "profiles", "athena.json"),
                profile.Identity, CleanName(start.Options.PlayerName), ports.Login);
            AdoptLocker();
            var settingsFile = GameSettings.FileFor(components.DataDirectory, profile.Identity.Changelist);
            if (GameSettings.Create(settingsFile, profile.Identity.Version, profile.Identity.Changelist))
                Write("settings", "Created a game settings file for this version.");
            Write("settings", GameSettings.Apply(settingsFile, components.Settings.Game, components.Settings.Keys)
                ? $"Game settings file updated: {components.Settings.Game.Count} settings and {components.Settings.Keys.Count} keys applied."
                : File.Exists(settingsFile) ? "Game settings file already matches, or was not recognised and left unchanged."
                : "No game settings file yet for this version; Fortnite creates it the first time it runs.");
            // The backend server saves player settings under this variable. Keep them with the app.
            var saved = Directory.CreateDirectory(Path.Combine(components.DataDirectory, "Saved")).FullName;
            var login = Track(group.Start(executable, [], line => Write("login", line),
                new Dictionary<string, string>
                {
                    ["LOCALAPPDATA"] = saved,
                    // Nobody plays on a server-only PC. No player can use this name, so it is never taken.
                    ["LIVENITE_PLAYER"] = start.Options.ServerOnly ? "-" : CleanName(start.Options.PlayerName),
                    ["LIVENITE_BUILD"] = profile.Identity.Version.Replace(".", ""),
                    ["LIVENITE_PEER"] = joining ? address : "",
                    ["LIVENITE_RADMIN"] = LanInterface.Active().FirstOrDefault(n => n.Radmin)?.Local.ToString() ?? "",
                    ["LIVENITE_HOST"] = start.Mode == SessionMode.PrivateMatch ? "yes" : "no",
                    ["LIVENITE_LOCKERS"] = joining ? "" : lockers,
                    [LoginServer.CalendarVariable] = joining ? "" : calendar
                }));
            await WaitAsync(() => LoginServer.TcpPortOpen(ports.Login) && LoginServer.TcpPortOpen(ports.Chat),
                login, LoginServerLimit, "The backend server").ConfigureAwait(false);
            await EquipLockerAsync().ConfigureAwait(false);
            lockerWatch = Task.Run(WatchLockerAsync);

            GroupProcess? server = null;
            if (!joining)
            {
                Report(MatchPhase.Starting, "Starting the game server");
                server = await StartGameAsync(hosting: true).ConfigureAwait(false);
                Report(MatchPhase.Starting, "Loading the game server");
                await LoadAsync(server, RuntimeComponent.GameServer).ConfigureAwait(false);
                await WaitAsync(() => controls!.Connected, server, TimeSpan.FromSeconds(60), "The LiveNite server control channel").ConfigureAwait(false);
                Write("controls", "Headless server connected.");
                await WaitAsync(() => LoginServer.UdpPortOpen(ports.Game), server, MapLimit, "The game server").ConfigureAwait(false);
            }

            if (start.Options.ServerOnly)
            {
                lock (stateLock)
                {
                    acceptsCommands = true;
                }
                Report(MatchPhase.Waiting, "The server is running. Players can join now.");
                await KeepAwakeUntilAsync(Task.WhenAny(login.Exited, server!.Exited)).ConfigureAwait(false);
                Finish(login.Exited.IsCompleted ? "The backend server closed."
                    : server.Failed ? "The game server crashed, so the match ended. Start the server again."
                    : "The game server closed.");
                return;
            }

            Report(joining ? MatchPhase.Starting : MatchPhase.Waiting, "Starting Fortnite");
            var client = await StartGameAsync(hosting: false).ConfigureAwait(false);
            lock (stateLock)
            {
                acceptsCommands = true;
            }
            Report(MatchPhase.Waiting, "Signed in. Press Play in Fortnite to enter the match.");

            // Others can keep playing after the local player leaves a hosted match.
            Task[] critical = server is null ? [login.Exited, client.Exited] : [login.Exited, server.Exited];
            var ended = Task.WhenAny(critical);
            if (server is not null && await Task.WhenAny(ended, client.Exited).WaitAsync(stopping.Token).ConfigureAwait(false) != ended)
            {
                Report(MatchPhase.Waiting, "You closed Fortnite. The game server is still running.");
            }
            var first = await ended.WaitAsync(stopping.Token).ConfigureAwait(false);
            Finish(first == login.Exited ? "The backend server closed."
                : server is null ? "Fortnite closed."
                : server.Failed ? "The game server crashed, so the match ended. Start a new session to play again."
                : "The game server closed.");
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            // This runs in the background, so every failure has to reach the session status.
            if (!stopping.IsCancellationRequested)
            {
                Write("error", error.ToString());
                Finish(error.Message);
            }
        }
    }

    // Nobody uses a server-only PC while others play, so Windows would put it to sleep.
    private async Task KeepAwakeUntilAsync(Task ended)
    {
        const uint systemRequired = 1;
        while (!ended.IsCompleted)
        {
            SetThreadExecutionState(systemRequired);
            await Task.WhenAny(ended, Task.Delay(TimeSpan.FromSeconds(30), stopping.Token)).ConfigureAwait(false);
            stopping.Token.ThrowIfCancellationRequested();
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint state);

    private void AdoptLocker()
    {
        try { locker!.AdoptPrevious(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Write("locker", $"Previous locker not saved. {error.Message}"); }
    }

    // A match is still playable without the saved locker, so a failure here never stops it.
    private async Task EquipLockerAsync()
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            Write("locker", $"Equipped {await locker!.ApplyAsync(limit.Token).ConfigureAwait(false)} saved items.");
        }
        catch (Exception error) when (!stopping.IsCancellationRequested && error is HttpRequestException or OperationCanceledException
            or IOException or InvalidDataException or System.Text.Json.JsonException)
        {
            stopping.Token.ThrowIfCancellationRequested();
            Write("locker", $"Saved locker not equipped. {error.Message}");
        }
    }

    private async Task WatchLockerAsync()
    {
        while (!stopping.IsCancellationRequested)
        {
            SaveLocker();
            await Task.Delay(2000, stopping.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private void SaveLocker()
    {
        try
        {
            if (locker?.Observe() == true) Write("locker", "Saved your locker changes.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Write("locker", $"Locker not saved. {error.Message}"); }
    }

    private async Task<GroupProcess> StartGameAsync(bool hosting)
    {
        // The host hashed this exact file before handing over the build root.
        var executable = Path.GetFullPath(Path.Combine(start.BuildRoot, profile.ClientPath));
        var folder = Path.GetDirectoryName(executable)!;

        // The client looks for its launchers. They stay suspended, so none of their code runs.
        foreach (var companion in new[] { "FortniteLauncher.exe", "FortniteClient-Win64-Shipping_EAC.exe" })
        {
            var path = Path.Combine(folder, companion);
            if (File.Exists(path))
            {
                try
                {
                    Track(group.Start(path, [], suspended: true));
                }
                catch (Win32Exception error)
                {
                    Write("launch", $"{companion} was not started. {error.Message}");
                }
            }
        }

        var name = hosting ? "server" : "client";
        // Only the server receives the private channel name.
        var environment = new Dictionary<string, string> { ["OPENSSL_ia32cap"] = "~0x20000000" };
        if (hosting)
        {
            environment[MatchControls.Variable] = controls!.Name;
            environment["LIVENITE_LOCKERS"] = lockers;
            // 12.61's server writes The Device's clock here for the login server's calendar.
            environment[LoginServer.CalendarVariable] = calendar;
        }
        var film = hosting || !version.ShowsFilm ? null : components.Settings.EventFilm;
        if (film is not null && !File.Exists(film))
        {
            Write("launch", "The video for the big screen was not found, so the screen stays black.");
            film = null;
        }
        if (film is not null) environment["LIVENITE_FILM"] = film;
        if (!hosting && LobbyPlaylist is { } lobbyPlaylist) environment["LIVENITE_PLAYLIST"] = lobbyPlaylist;
        var signedIn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (hosting)
        {
            serverDesktop = ServerDesktop.TryCreate();
            Write("launch", serverDesktop == null ? "Host using fallback window management" : "Host using separate desktop");
        }
        var process = Track(group.Start(executable, GameArguments(hosting), line =>
        {
            if (hosting && profile.Identity.Version == "7.20" && MissingIceStormActor(line))
                iceStormError = true;
            Write(name, line);
            if (line.Contains("[UOnlineAccountCommon::ContinueLoggingIn]") && line.Contains("(Completed)"))
            {
                signedIn.TrySetResult();
            }
            else if (Crashes.Any(line.Contains))
            {
                signedIn.TrySetException(new IOException($"The game {name} crashed while starting. See the session log."));
            }
            else if (SignInFailures.Any(line.Contains))
            {
                signedIn.TrySetException(new IOException($"The game {name} could not sign in. See the session log."));
            }
        }, environment, hidden: hosting, serverDesktop: hosting ? serverDesktop : null));
        if (hosting && serverDesktop == null)
        {
            windows = Task.Run(() => ManageWindowsAsync(process));
        }

        // The login redirect and memory fix need this Microsoft file. Older builds and a new Windows do not have it.
        if (components.PathOf(RuntimeComponent.VisualCRuntime) is { } runtime && NeedsRuntime(folder, Environment.SystemDirectory, Path.GetFileName(runtime)))
        {
            await LoadAsync(process, RuntimeComponent.VisualCRuntime).ConfigureAwait(false);
            Write("launch", "Windows has no Visual C++ runtime of its own, so the game uses LiveNite's copy.");
        }
        await LoadAsync(process, RuntimeComponent.LoginRedirect).ConfigureAwait(false);
        // Loaded before the lobby opens. It waits for the game window, then does what the version needs (see LiveNiteClient.h).
        if (!hosting && (film is not null || LobbyPlaylist is not null || version.RelightsLobby || version.QuietsVault || version.NamesGlider || version.ShowsBlackHole) && components.PathOf(RuntimeComponent.LobbyFix) is not null)
        {
            await LoadAsync(process, RuntimeComponent.LobbyFix).ConfigureAwait(false);
        }
        Report(MatchPhaseNow, hosting ? "Signing in the game server" : "Signing in to Fortnite");
        var first = await Task.WhenAny(signedIn.Task, process.Exited, Task.Delay(SignInLimit, stopping.Token)).ConfigureAwait(false);
        stopping.Token.ThrowIfCancellationRequested();
        if (first != signedIn.Task)
        {
            throw new IOException(first == process.Exited
                ? $"The game {name} closed before signing in. See the session log."
                : $"The game {name} did not sign in within {SignInLimit.TotalMinutes:0} minutes. See the session log.");
        }
        await signedIn.Task.ConfigureAwait(false);

        if (components.PathOf(RuntimeComponent.MemoryFix) is not null)
        {
            await LoadAsync(process, RuntimeComponent.MemoryFix).ConfigureAwait(false);
        }
        return process;
    }

    internal static bool NeedsRuntime(string gameFolder, string systemFolder, string file)
        => !File.Exists(Path.Combine(gameFolder, file)) && !File.Exists(Path.Combine(systemFolder, file));

    private async Task LoadAsync(GroupProcess process, RuntimeComponent component)
    {
        int tries = await process.LoadLibraryAsync(components.PathOf(component)!, stopping.Token).ConfigureAwait(false);
        if (tries > 1) Write("launch", $"{RuntimeComponentStore.FileNameOf(component)} loaded on try {tries}.");
    }

    private IEnumerable<string> GameArguments(bool hosting)
    {
        var account = hosting ? "LiveNiteHost" : CleanName(start.Options.PlayerName);
        string[] arguments =
        [
            "-epicapp=Fortnite", "-epicenv=Prod", "-epiclocale=en-us", "-epicportal", "-skippatchcheck",
            "-nobe", "-fromfl=eac", "-fltoken=3db3ba5dcbd2e16703f3978d",
            $"-AUTH_LOGIN={account}@livenite.local", "-AUTH_PASSWORD=LiveNite", "-AUTH_TYPE=epic"
        ];
        // The server cannot hide its window until it has loaded, and would otherwise open in the player's saved
        // fullscreen mode. Start it small and off-screen.
        return !hosting ? arguments
            : [.. arguments, "-nosplash", "-nosound", "-nullrhi", "-windowed", "-ResX=320", "-ResY=180", "-WinX=-32000", "-WinY=-32000"];
    }

    private async Task ManageWindowsAsync(GroupProcess server)
    {
        var view = new ServerWindows(server.Id);
        while (!server.Exited.IsCompleted && !stopping.IsCancellationRequested)
        {
            view.Hide();
            await Task.Delay(100).ConfigureAwait(false);
        }
    }

    // The game server writes its logs beside the game. Move this session's files out of the build.
    private void CollectServerLogs()
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(Path.Combine(start.BuildRoot, profile.ClientPath)))!;
        foreach (var name in new[] { "reboot.log", "ObjectsDump.txt" })
        {
            var source = new FileInfo(Path.Combine(folder, name));
            try
            {
                if (source.Exists && source.LastWriteTimeUtc >= startedAt)
                {
                    source.MoveTo(Path.Combine(components.DataDirectory, "Logs", $"server-{name}"), overwrite: true);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Write("session", $"{name} was left in the game folder. {error.Message}");
            }
        }
    }

    // Ends the log with what LiveNite.Client.dll did in the player's game and a summary of the match.
    private void WriteReport()
    {
        try
        {
            if (version.PlayerLog is { } name)
            {
                var player = new FileInfo(Path.Combine(components.DataDirectory, "Logs", name));
                if (player.Exists && player.LastWriteTimeUtc >= startedAt)
                    foreach (var line in SessionLogs.ReadLines(player.FullName).Take(2000)) Write("player", line);
            }
            var report = MatchReport.Read(SessionLogs.ReadLines(logPath), version,
                start.Mode != SessionMode.JoinMatch, !start.Options.ServerOnly);
            var title = $"Fortnite {profile.Identity.Version} · {startedAt.ToLocalTime():d MMM, HH:mm}";
            foreach (var line in SessionLogs.Summarize(title, report)) Write("report", line);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Write("session", $"The match summary was not written. {error.Message}");
        }
    }

    internal static string CleanName(string? name)
    {
        var clean = string.Concat((name ?? "").Where(char.IsAsciiLetterOrDigit).Take(16));
        return clean.Length == 0 || clean.Equals("LiveNiteHost", StringComparison.OrdinalIgnoreCase) ? "Player" : clean;
    }

    private async Task WaitAsync(Func<bool> ready, GroupProcess process, TimeSpan limit, string name)
    {
        var deadline = DateTimeOffset.UtcNow + limit;
        while (!ready())
        {
            if (process.Exited.IsCompleted)
            {
                throw new IOException($"{name} closed before it was ready. See the session log.");
            }
            if (DateTimeOffset.UtcNow > deadline)
            {
                throw new IOException($"{name} was not ready within {limit.TotalMinutes:0} minutes. See the session log.");
            }
            await Task.Delay(250, stopping.Token).ConfigureAwait(false);
        }
    }

    private MatchPhase MatchPhaseNow
    {
        get
        {
            lock (stateLock)
            {
                return phase;
            }
        }
    }

    private GroupProcess Track(GroupProcess process)
    {
        processes.Add(process);
        return process;
    }

    private void Report(MatchPhase next, string message)
    {
        lock (stateLock)
        {
            phase = next;
            detail = message;
            revision++;
        }
        Write("session", message);
    }

    private void Finish(string message)
    {
        lock (stateLock)
        {
            acceptsCommands = false;
        }
        Report(MatchPhase.Ended, message);
        group.Dispose();
    }

    private void Write(string source, string line)
    {
        lock (log)
        {
            if (log.BaseStream is not null)
            {
                diagnostics?.Observe(source, line);
                if (source == "login" && line.Contains("ExpressLogger"))
                {
                    if (SeasonXDiagnostics.HttpStatus(line) is not { } summary) return;
                    line = summary;
                }
                log.WriteLine($"{DateTime.Now:HH:mm:ss} [{source}] {line}");
                log.Flush();
            }
        }
    }
}
