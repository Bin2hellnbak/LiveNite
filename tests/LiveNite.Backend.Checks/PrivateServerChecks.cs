using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using LiveNite.Backend;
using LiveNite.Backend.PrivateServer;
using LiveNite.Core;

// Runs the real launch sequence against stand-ins. This executable is copied under each program's name,
// and harmless copies of a Windows library take the place of the third-party DLLs.
[SupportedOSPlatform("windows")]
static class PrivateServerChecks
{
    private const string MarkerVariable = "LIVENITE_CHECK_MARKERS";
    private const string PortsVariable = "LIVENITE_CHECK_PORTS";
    private const string ClientPath = "FortniteGame/Binaries/Win64/FortniteClient-Win64-Shipping.exe";

    public static bool RunStandIn(string[] args)
    {
        if (Environment.GetEnvironmentVariable(MarkerVariable) is not { } markers)
        {
            return false;
        }
        var ports = Environment.GetEnvironmentVariable(PortsVariable)!.Split(',').Select(int.Parse).ToArray();
        switch (Path.GetFileNameWithoutExtension(Environment.ProcessPath))
        {
            case "BackendServer":
                File.Copy(Path.Combine("Config", "config.ini"), Path.Combine(markers, "config.ini"), overwrite: true);
                File.WriteAllText(Path.Combine(markers, "login-saves"), Environment.GetEnvironmentVariable("LOCALAPPDATA"));
                _ = RefuseRequestsAsync(ports[0]);
                new TcpListener(IPAddress.Loopback, ports[1]).Start();
                break;
            case "FortniteLauncher":
                File.WriteAllText(Path.Combine(markers, "launcher-ran"), "");
                break;
            case "FortniteClient-Win64-Shipping":
                bool hosting = args.Contains("-nullrhi");
                File.WriteAllLines(Path.Combine(markers, hosting ? "server-args" : "client-args"),
                    [.. args, $"desktop={CurrentDesktop()}", $"ssl={Environment.GetEnvironmentVariable("OPENSSL_ia32cap")}"]);
                WaitForModule("sinum.dll");
                if (args.Any(item => item.Contains("=Rejected@")))
                {
                    Console.WriteLine("LogOnline: Unable to login to Fortnite servers");
                    break;
                }
                Console.WriteLine("LogOnlineAccount: [UOnlineAccountCommon::ContinueLoggingIn] Login: (Completed)");
                if (hosting)
                {
                    WaitForModule("LiveNite.Server.dll");
                    _ = new UdpClient(new IPEndPoint(IPAddress.Loopback, ports[2]));
                    File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "reboot.log"), "log");
                    ControlChecks.RunServer(markers);
                }
                else if (File.Exists(Path.Combine(markers, "close-client")))
                {
                    Thread.Sleep(1500);
                    return true;
                }
                break;
            default:
                return false;
        }
        Thread.Sleep(Timeout.Infinite);
        return true;
    }

    // Answers like a login server without profiles, so a session also starts when the locker cannot be equipped.
    private static async Task RefuseRequestsAsync(int port)
    {
        var listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();
        while (true)
        {
            using var client = await listener.AcceptTcpClientAsync();
            var stream = client.GetStream();
            _ = await stream.ReadAsync(new byte[4096]);
            await stream.WriteAsync("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray());
        }
    }

    private static void WaitForModule(string name)
    {
        while (true)
        {
            using var self = Process.GetCurrentProcess();
            if (self.Modules.Cast<ProcessModule>().Any(module => module.ModuleName.Equals(name, StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }
            Thread.Sleep(50);
        }
    }

    public static async Task RunAsync(string scratch, Action<bool, string> check)
    {
        // Spaces and non-ASCII characters are common in real install paths.
        var build = Path.Combine(scratch, "game bûild");
        var gameFolder = Path.GetDirectoryName(Path.Combine(build, ClientPath))!;
        var tools = Path.Combine(scratch, "rüntime files");
        var backend = Path.Combine(tools, "backend");
        var markers = Directory.CreateDirectory(Path.Combine(scratch, "markers")).FullName;
        CopyStandIn(gameFolder, "FortniteClient-Win64-Shipping.exe", "FortniteLauncher.exe");
        CopyStandIn(backend, "BackendServer.exe");
        Directory.CreateDirectory(Path.Combine(backend, "Config"));
        File.WriteAllText(Path.Combine(backend, "Config", "config.ini"),
            "[GameServer]\r\n# ip=comment\r\nip=127.0.0.1\r\nport=7777\r\n[Lobby]\r\nplaylist=\r\n[Events]\r\nbEnableGeodeEvent=false\r\n"
            + "geodeEventStartDate=2020-01-01T00:00:00.000Z\r\nbEnableCrackInTheSky=false\r\nbOther=false\r\n[Profile]\r\nbCompletedSeasonalQuests=false\r\n");
        var library = Path.Combine(Environment.SystemDirectory, "version.dll");
        foreach (var name in new[] { "sinum.dll", "memory.dll", "LiveNite.Client.dll", "vcruntime140_1.dll", "cobalt.dll" })
        {
            File.Copy(library, Path.Combine(tools, name));
        }

        var ports = new PrivateServerPorts(FreePort(), FreePort(), FreePort());
        Environment.SetEnvironmentVariable(MarkerVariable, markers);
        Environment.SetEnvironmentVariable(PortsVariable, $"{ports.Login},{ports.Chat},{ports.Game}");
        var client = Path.Combine(build, ClientPath);
        var bytes = File.ReadAllBytes(client);
        var profile = new BuildProfile(new BuildIdentity("4.5", 1),
            new EventProfile("Event", new DateOnly(2018, 6, 30), "") { Key = "blast-off" }, ClientPath,
            [new CatalogFile(ClientPath, bytes.Length, Convert.ToHexString(SHA256.HashData(bytes)))]);

        var appFolder = Path.Combine(scratch, "app");
        var components = new RuntimeComponentStore(appFolder);
        Install(components, tools);
        check(components.Settings.Components.Count == 5 && components.Missing(SessionMode.Standalone).SequenceEqual([RuntimeComponent.GameServer])
            && components.Missing(SessionMode.JoinMatch).Count == 0, "A missing game server is named.");

        await using var firstHost = new LocalSessionHost(new BuildInspector(profile), [new PrivateServerAdapter(components, profile, ports)]);
        var host = firstHost;
        var request = new StartSessionRequest(build, SessionMode.Standalone,
            Options: new SessionOptions("Tester One!", EventAfter: TimeSpan.FromMinutes(30)));
        check(await FailureAsync(() => host.StartAsync(request)) == BackendFailure.RuntimeUnavailable,
            "An incomplete runtime cannot start.");

        var gameServer = Path.Combine(tools, "LiveNite.Server.dll");
        File.Copy(library, gameServer);
        Install(components, tools);
        File.AppendAllText(components.PathOf(RuntimeComponent.GameServer)!, "changed");
        check(await FailureAsync(() => host.StartAsync(request)) == BackendFailure.IntegrityFailure,
            "A stored runtime file that changed is rejected.");
        Install(components, tools);

        // Everything after this point runs from a moved app folder with the original files out of reach.
        var originalConfig = File.ReadAllText(Path.Combine(backend, "Config", "config.ini"));
        Directory.Move(tools, Path.Combine(scratch, "originals moved away"));
        backend = Path.Combine(scratch, "originals moved away", "backend");
        var movedFolder = Path.Combine(scratch, "moved äpp");
        Directory.Move(appFolder, movedFolder);
        components = new RuntimeComponentStore(movedFolder);
        components.Load();
        check(components.Missing(SessionMode.Standalone).Count == 0 && components.PathOf(RuntimeComponent.MemoryFix) is not null
            && Enum.GetValues<RuntimeComponent>().All(item => components.PathOf(item)!.StartsWith(movedFolder))
            && Directory.GetDirectories(Path.Combine(components.DataDirectory, "Runtime")).Length == 1,
            "Moving the app folder keeps its runtime files without the originals.");
        await using var movedHost = new LocalSessionHost(new BuildInspector(profile), [new PrivateServerAdapter(components, profile, ports)]);
        host = movedHost;

        using (var blocker = new TcpListener(IPAddress.Loopback, ports.Login))
        {
            blocker.Start();
            check(await FailureAsync(() => host.StartAsync(request)) == BackendFailure.RuntimeUnavailable,
                "A port owned by another program is reported.");
        }

        var started = await host.StartAsync(request);
        check(started is { Phase: MatchPhase.Starting, Loading: true }, "A session reports that it is starting.");
        var ready = await UntilAsync(host, snapshot => snapshot.Detail!.StartsWith("Signed in"));
        check(ready is { Phase: MatchPhase.Waiting, MatchId: null, Loading: false },
            "Login server, game server and client start in order with their libraries loaded.");
        check(ready.Events.Single() is { Phase: EventPhase.Scheduled, Controls: EventControls.None },
            "The rocket launch is reported as scheduled, not as played.");
        check(File.ReadAllText(Path.Combine(markers, "login-saves")) == Path.Combine(components.DataDirectory, "Saved"),
            "The login server keeps its saves inside the app folder.");
        var config = File.ReadAllText(Path.Combine(markers, "config.ini"));
        check(config.Contains("bCompletedSeasonalQuests=true"), "A new profile hides seasonal quest objects by default.");
        check(config.Contains("bEnableGeodeEvent=true") && config.Contains("# ip=comment") && config.Contains("bOther=false")
            && config.Contains($"port={ports.Game}") && !config.Contains("2020-01-01"), "The event calendar reaches the login server.");
        check(config.Contains("playlist=Playlist_DefaultSolo"), "The lobby gets the playlist the game server runs.");
        check(LoginServer.Configure("[GameServer]\nip=x\nport=1\n[Events]\nbEnableGeodeEvent=false\nbEnableCrackInTheSky=false\n[Profile]\nbCompletedSeasonalQuests=false\n",
            "127.0.0.1", 7777, null, lobbyPlaylist: "Playlist_DefaultDuo").EndsWith("[Lobby]\nplaylist=Playlist_DefaultDuo\n"),
            "A login config from an older release gets the lobby's playlist too.");
        check(File.ReadAllText(Path.Combine(backend, "Config", "config.ini")) == originalConfig,
            "The original runtime folder is not modified.");
        var clientArguments = File.ReadAllLines(Path.Combine(markers, "client-args"));
        var serverArguments = File.ReadAllLines(Path.Combine(markers, "server-args"));
        check(clientArguments.Contains($"desktop={CurrentDesktop()}")
            && serverArguments.Any(line => line.StartsWith("desktop=LiveNite-Host-", StringComparison.Ordinal)),
            "Only the headless host starts on a separate desktop.");
        check(clientArguments.Contains("-AUTH_LOGIN=TesterOne@livenite.local") && !clientArguments.Contains("-nullrhi")
            && !clientArguments.Contains("-windowed") && serverArguments.Contains("-windowed") && serverArguments.Contains("-WinX=-32000")
            && serverArguments.Contains("-AUTH_LOGIN=LiveNiteHost@livenite.local") && serverArguments.Contains("ssl=~0x20000000"),
            "The client and server receive separate accounts and launch options.");
        check(ready.HostPanel is { Connected: true, Ready: true }, "Headless server reports it can receive commands.");
        await host.PressHostControlAsync(started.SessionId, HostAction.StartEvent);
        check(File.Exists(Path.Combine(markers, "rocket")) && !File.Exists(Path.Combine(markers, "bus")),
            "The rocket can be requested independently of the bus.");
        await host.PressHostControlAsync(started.SessionId, HostAction.StartBus);
        check(File.Exists(Path.Combine(markers, "bus")) && (await host.StatusAsync())?.HostPanel is { BusResult: not null, EventResult: not null },
            "Both game-thread acknowledgements reach Sessions without a control window.");
        check(await FailureAsync(() => host.PressHostControlAsync(started.SessionId, HostAction.StartBus)) == BackendFailure.EventStateConflict,
            "A duplicate bus request is rejected.");
        check(await FailureAsync(() => host.PressHostControlAsync(Guid.NewGuid(), HostAction.StartBus)) == BackendFailure.SessionNotFound,
            "Stale controls cannot target a different session.");
        check(StandIns(scratch).Count(name => name == "FortniteLauncher") == 2 && !File.Exists(Path.Combine(markers, "launcher-ran")),
            "Launcher companions stay suspended and never run.");

        await host.StopAsync(started.SessionId);
        await NoneRunningAsync(scratch);
        check(true, "Ending a session closes every process it started.");
        check(!File.Exists(Path.Combine(gameFolder, "reboot.log"))
            && File.Exists(Path.Combine(components.DataDirectory, "Logs", "server-reboot.log")), "Server logs are moved out of the game folder.");

        started = await host.StartAsync(request);
        await UntilAsync(host, snapshot => snapshot.Detail!.StartsWith("Signed in"));
        File.WriteAllText(Path.Combine(markers, "crash-server"), "");
        var crashed = await UntilAsync(host, snapshot => snapshot.Phase == MatchPhase.Ended);
        check(!crashed.Loading && crashed.Detail!.Contains("crashed"), "A game server crash is reported as a crash.");
        await host.StopAsync(started.SessionId);
        File.Delete(Path.Combine(markers, "crash-server"));

        File.WriteAllText(Path.Combine(markers, "close-client"), "");
        started = await host.StartAsync(request);
        var closed = await UntilAsync(host, snapshot => snapshot.Detail!.StartsWith("You closed"));
        check(closed.Phase == MatchPhase.Waiting, "The game server keeps running after the local player leaves.");
        check(File.ReadAllText(Path.Combine(markers, "config.ini")).Length == config.Length, "Repeated sessions do not grow the login config.");
        await host.StopAsync(started.SessionId);
        File.Delete(Path.Combine(markers, "close-client"));
        await NoneRunningAsync(scratch);

        File.Delete(Path.Combine(markers, "client-args"));
        check(await FailureAsync(() => host.StartAsync(request with { Options = request.Options! with { ServerOnly = true } }))
            == BackendFailure.InvalidRequest, "Only a private match can run without the local game.");
        started = await host.StartAsync(request with { Mode = SessionMode.PrivateMatch, Options = request.Options! with { ServerOnly = true } });
        check(started is { Loading: true, ServerOnly: true }, "A server on its own reports that it is loading.");
        var alone = await UntilAsync(host, snapshot => snapshot.Detail!.StartsWith("The server is running"));
        check(alone is { Phase: MatchPhase.Waiting, Loading: false, HostPanel.Connected: true }
            && !File.Exists(Path.Combine(markers, "client-args")), "A server can run without starting the local game.");
        await host.PressHostControlAsync(started.SessionId, HostAction.StartBus);
        check((await host.StatusAsync())?.HostPanel?.BusResult != null, "A server on its own accepts host controls.");
        File.WriteAllText(Path.Combine(markers, "crash-server"), "");
        crashed = await UntilAsync(host, snapshot => snapshot.Phase == MatchPhase.Ended);
        check(crashed.Detail!.Contains("crashed"), "A crash is reported when the server runs on its own.");
        await host.StopAsync(started.SessionId);
        File.Delete(Path.Combine(markers, "crash-server"));
        await NoneRunningAsync(scratch);

        components.SetHideQuestObjects(false);
        var reloadedSettings = new RuntimeComponentStore(movedFolder);
        reloadedSettings.Load();
        check(!reloadedSettings.Settings.HideQuestObjects, "Quest preference persists across app restarts.");
        check(!reloadedSettings.Settings.EventTimer && reloadedSettings.Settings.EventTimerMinutes == 5,
            "Settings saved before the event timer was kept start with it off, at 5 minutes.");
        components.SetEventTimer(true, 2);
        reloadedSettings.Load();
        check(reloadedSettings.Settings.EventTimer && reloadedSettings.Settings.EventTimerMinutes == 2, "The event timer and its minutes persist.");
        components.SetEventFilm(@"C:\Videos\my film é.mp4");
        reloadedSettings.Load();
        check(reloadedSettings.Settings.EventFilm == @"C:\Videos\my film é.mp4" && !reloadedSettings.Settings.HideQuestObjects,
            "The big screen video is remembered and changes nothing else.");
        components.SetEventFilm(null);
        reloadedSettings.Load();
        check(reloadedSettings.Settings.EventFilm == null, "The big screen video can be removed.");
        check(Versions.For(LegacyBuilds.Identify("++Fortnite+Release-11.30-CL-10708866")!).ShowsFilm
            && !Versions.For(LegacyBuilds.Identify("++Fortnite+Release-11.31-CL-10800459")!).ShowsFilm,
            "Only 11.30 plays a video on the big screen.");
        check(await FailureAsync(() => host.StartAsync(request with { Mode = SessionMode.JoinMatch })) == BackendFailure.InvalidRequest,
            "Joining requires a valid host address.");
        File.Delete(Path.Combine(markers, "server-args"));
        started = await host.StartAsync(new StartSessionRequest(build, SessionMode.JoinMatch,
            Options: new SessionOptions("Guest", "192.168.1.20", TimeSpan.FromMinutes(30))));
        var joined = await UntilAsync(host, snapshot => snapshot.Detail!.StartsWith("Signed in"));
        check(joined.HostPanel == null && await FailureAsync(() => host.PressHostControlAsync(joined.SessionId,
            HostAction.StartEvent)) == BackendFailure.EventUnavailable, "A LAN guest cannot use the host controls.");
        config = File.ReadAllText(Path.Combine(markers, "config.ini"));
        check(config.Contains("bCompletedSeasonalQuests=false"), "LAN guests can restore active seasonal quests.");
        check(joined.Events.Count == 0 && config.Contains("ip=192.168.1.20") && config.Contains("bEnableGeodeEvent=false")
            && !File.Exists(Path.Combine(markers, "server-args")), "Joining points the client at the host without starting a server.");
        check(config.Contains("playlist=\n") || config.Contains("playlist=\r\n"), "Without the host's announcement the lobby is left as it is.");
        await host.StopAsync(started.SessionId);
        await NoneRunningAsync(scratch);

        started = await host.StartAsync(new StartSessionRequest(build, SessionMode.JoinMatch,
            Options: new SessionOptions("Rejected", "192.168.1.20")));
        var failed = await UntilAsync(host, snapshot => snapshot.Phase == MatchPhase.Ended);
        check(failed.Detail!.Contains("could not sign in"), "A failed sign-in ends the session with a reason.");
        await NoneRunningAsync(scratch);
        await host.StopAsync(started.SessionId);
        Environment.SetEnvironmentVariable(MarkerVariable, null);
    }

    public static void CheckText(Action<bool, string> check)
    {
        const string status = """{"name":"ExpressLogger","request":{"url":"/fortnite/api/cloudstorage/system?private=hidden","headers":{"authorization":"hidden"}},"response":{"status_code":404}}""";
        check(SeasonXDiagnostics.HttpStatus(status) == "Hotfix list HTTP 404"
            && SeasonXDiagnostics.HttpStatus(status.Replace("404", "200")) == "Hotfix list HTTP 200"
            && SeasonXDiagnostics.HttpStatus("ExpressLogger {") == null, "The 10.40 report records only the route label and response code.");
        check(PrivateServerSession.MissingIceStormActor("CallFunc_GetAllActorsOfClass_OutActors1 of length 0 BP_MooneyScripting")
            && !PrivateServerSession.MissingIceStormActor("GetAllActorsOfClass of length 0 BP_Other")
            && !PrivateServerSession.MissingIceStormActor("BP_MooneyScripting loaded"), "Recognize the Ice Storm missing actor error only.");
        CheckLocker(check);
    }

    // Puts the stand-ins where an installed release keeps its files.
    private static void Install(RuntimeComponentStore components, string tools)
    {
        var files = new Dictionary<string, object>();
        foreach (var component in Enum.GetValues<RuntimeComponent>())
        {
            bool login = component == RuntimeComponent.LoginServer;
            var name = RuntimeComponentStore.FileNameOf(component);
            var source = Path.Combine(tools, login ? "backend" : "");
            if (!File.Exists(Path.Combine(source, name))) continue;
            var target = Path.Combine(components.DataDirectory, "Runtime", login ? "LoginServer" : "");
            foreach (var file in login ? Directory.GetFiles(source, "*", SearchOption.AllDirectories) : [Path.Combine(source, name)])
            {
                var copy = Path.Combine(target, Path.GetRelativePath(source, file));
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                File.Copy(file, copy, overwrite: true);
            }
            var path = Path.Combine(target, name);
            files[component.ToString()] = new { path = Path.GetRelativePath(components.DataDirectory, path),
                sha256 = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path))) };
        }
        File.WriteAllText(Path.Combine(components.DataDirectory, "runtime.json"), System.Text.Json.JsonSerializer.Serialize(new { components = files }));
        components.Load();
    }

    private static void CheckLocker(Action<bool, string> check)
    {
        using var document = System.Text.Json.JsonDocument.Parse("""
            {"items":{"AthenaCharacter:A":{"templateId":"AthenaCharacter:A","attributes":{"variants":[{"channel":"Material","active":"Mat1"}]}},
            "random-key":{"templateId":"AthenaBackpack:B"},
            "loadout":{"attributes":{"banner_icon_template":"I","banner_color_template":"C","locker_slots_data":{"slots":{"Character":{"items":[""]},"Dance":{"items":["","",""]}}}}}},
            "stats":{"attributes":{"loadouts":["loadout"],"favorite_character":"","favorite_backpack":"","favorite_dance":["","",""],"banner_icon":"I","banner_color":"C"}}}
            """);
        var profile = document.RootElement;
        var blank = LockerSync.Read(profile, modern: false);
        var picked = new Locker { Slots = new(blank.Slots) { ["Character"] = "AthenaCharacter:A" },
            Styles = { ["AthenaCharacter:A"] = [new("Material", "Mat2")] } };
        var saved = LockerSync.Merge(new Locker { Slots = { ["Glider"] = "AthenaGlider:Newer" } }, blank, picked)!;
        check(saved["Character"] == "AthenaCharacter:A" && saved["Glider"] == "AthenaGlider:Newer" && saved["Backpack"] == null
            && saved.Styles["AthenaCharacter:A"][0].Active == "Mat2" && LockerSync.Merge(saved, picked, picked) == null,
            "Only locker slots the player changed are saved, with their styles.");
        check(LockerSync.Merge(saved, picked, blank)!["Character"] == "", "Removing an item is remembered too.");

        saved.Slots["Backpack"] = "AthenaBackpack:B";
        saved.Slots["Dance2"] = "AthenaCharacter:A";
        string Sent(bool modern, string version = "10.40") => string.Join("\n", LockerSync.Commands(profile, saved, modern, LockerSync.RandomSlots(version))
            .Select(item => item.Command + System.Text.Json.JsonSerializer.Serialize(item.Body)));
        string old = Sent(false), modern = Sent(true);
        check(old.Split('\n').Length == 3 && old.Contains("EquipBattleRoyaleCustomization") && old.Contains("random-key")
            && old.Contains("Mat2") && old.Contains("\"indexWithinSlot\":2") && !old.Contains("Newer"),
            "Older versions receive the saved locker, without items the server lacks.");
        check(modern.Split('\n').Length == 3 && modern.Contains("SetCosmeticLockerSlot") && modern.Contains("\"lockerItem\":\"loadout\"")
            && modern.Contains("\"slotIndex\":2") && !modern.Contains("Equip"), "Season 12 and later receive the same locker in their own format.");
        check(!LockerSync.UsesLockerItem("10.40") && !LockerSync.UsesLockerItem("11.30") && LockerSync.UsesLockerItem("12.41")
            && LockerSync.UsesLockerItem("14.60"), "Season 11 still keeps equipped items the older way.");

        saved.Slots["MusicPack"] = "AthenaMusicPack:musicpack_random";
        saved.Slots["LoadingScreen"] = "AthenaLoadingScreen:lsid_random";
        var shuffled = Sent(false);
        check(shuffled.Contains("\"slotName\":\"MusicPack\",\"itemToSlot\":\"AthenaMusicPack:musicpack_random\"")
            && shuffled.Contains("\"itemToSlot\":\"AthenaLoadingScreen:lsid_random\"") && Sent(true).Contains("musicpack_random"),
            "Random music and loading screens carry over between versions.");
        saved.Slots["SkyDiveContrail"] = "AthenaSkyDiveContrail:trails_random";
        saved.Slots["Glider"] = "AthenaGlider:glider_random";
        saved.Slots["ItemWrap3"] = "AthenaItemWrap:wrap_random";
        var season4 = Sent(false, "4.5");
        check(season4.Contains("trails_random") && season4.Contains("glider_random") && season4.Contains("lsid_random") && !season4.Contains("musicpack_random") && !season4.Contains("wrap_random")
            && Sent(false, "5.30").Contains("wrap_random"), "4.5 receives Random for everything it has it for, which leaves out music and wraps.");
        check(!Sent(false, "3.5").Contains("_random"), "Versions without random keep their own items.");
    }

    private static void CopyStandIn(string folder, params string[] names)
    {
        Directory.CreateDirectory(folder);
        var self = Path.Combine(AppContext.BaseDirectory, "LiveNite.Backend.Checks");
        foreach (var file in Directory.GetFiles(AppContext.BaseDirectory))
        {
            File.Copy(file, Path.Combine(folder, Path.GetFileName(file)));
        }
        foreach (var name in names)
        {
            File.Copy(self + ".exe", Path.Combine(folder, name));
        }
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task<BackendFailure?> FailureAsync(Func<Task> work)
    {
        try
        {
            await work();
            return null;
        }
        catch (BackendException error)
        {
            return error.Failure;
        }
    }

    private static async Task<RuntimeSnapshot> UntilAsync(LocalSessionHost host, Func<RuntimeSnapshot, bool> condition)
    {
        var deadline = Stopwatch.StartNew();
        while (true)
        {
            var snapshot = await host.StatusAsync() ?? throw new InvalidOperationException("The session disappeared.");
            if (condition(snapshot))
            {
                return snapshot;
            }
            if (snapshot.Phase == MatchPhase.Ended || deadline.Elapsed > TimeSpan.FromSeconds(60))
            {
                throw new InvalidOperationException($"Unexpected session state: {snapshot.Phase}, {snapshot.Detail}");
            }
            await Task.Delay(100);
        }
    }

    // Only counts stand-ins started from this run's scratch folder.
    private static string[] StandIns(string scratch)
        => [.. new[] { "BackendServer", "FortniteLauncher", "FortniteClient-Win64-Shipping" }
            .SelectMany(name => Process.GetProcessesByName(name).Where(process => IsBelow(scratch, process)).Select(_ => name))];

    // A suspended process has no module list yet, so ask Windows for its image path.
    private static bool IsBelow(string folder, Process process)
    {
        const uint QueryLimitedInformation = 0x1000;
        var handle = OpenProcess(QueryLimitedInformation, false, process.Id);
        if (handle == 0)
        {
            return false;
        }
        try
        {
            var path = new char[1024];
            int length = path.Length;
            return QueryFullProcessImageNameW(handle, 0, path, ref length)
                && new string(path, 0, length).StartsWith(folder, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    private static string CurrentDesktop()
    {
        const int name = 2;
        var buffer = new System.Text.StringBuilder(256);
        if (!GetUserObjectInformationW(GetThreadDesktop(GetCurrentThreadId()), name, buffer, buffer.Capacity * 2, out _))
            throw new System.ComponentModel.Win32Exception();
        return buffer.ToString();
    }

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern nint GetThreadDesktop(uint id);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern bool GetUserObjectInformationW(nint desktop, int index, System.Text.StringBuilder buffer, int bytes, out int size);

    [DllImport("kernel32.dll")]
    private static extern nint OpenProcess(uint access, bool inherit, int id);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageNameW(nint process, uint flags, [Out] char[] path, ref int length);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(nint handle);

    private static async Task NoneRunningAsync(string scratch)
    {
        for (int attempt = 0; attempt < 50; attempt++)
        {
            if (StandIns(scratch).Length == 0)
            {
                return;
            }
            await Task.Delay(100);
        }
        throw new InvalidOperationException("A session process was left running.");
    }
}
