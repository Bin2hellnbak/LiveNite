using System.Diagnostics;
using System.Runtime.Versioning;
using LiveNite.Backend;
using LiveNite.Backend.PrivateServer;
using Signal = LiveNite.Backend.PrivateServer.MatchControls.Signal;

[SupportedOSPlatform("windows")]
internal static class ControlChecks
{
    // The server writes the version back once it knows it matches the game.
    private static void Accept(string name, int release)
    {
        using var map = System.IO.MemoryMappedFiles.MemoryMappedFile.OpenExisting(name + ".settings");
        using var data = map.CreateViewAccessor();
        data.Write(44, release == 0 ? data.ReadInt32(0) : release);
    }

    private static EventWaitHandle Open(string name, Signal signal) => EventWaitHandle.OpenExisting($"{name}.{(int)signal}");

    public static void RunServer(string markers)
    {
        var name = Environment.GetEnvironmentVariable(MatchControls.Variable)!;
        using var attached = Open(name, Signal.Attached);
        using var ready = Open(name, Signal.Ready);
        using var bus = Open(name, Signal.Bus);
        using var rocket = Open(name, Signal.Event);
        using var busDone = Open(name, Signal.BusDone);
        using var rocketDone = Open(name, Signal.EventDone);
        Accept(name, 0);
        attached.Set();
        ready.Set();
        while (!File.Exists(Path.Combine(markers, "crash-server")))
        {
            if (bus.WaitOne(10))
            {
                File.WriteAllText(Path.Combine(markers, "bus"), "");
                busDone.Set();
            }
            if (rocket.WaitOne(10))
            {
                File.WriteAllText(Path.Combine(markers, "rocket"), "");
                rocketDone.Set();
            }
        }
        Environment.Exit(unchecked((int)0xC0000005));
    }

    internal static async Task RunAsync(string scratch, Action<bool, string> check)
    {
        using var controls = new MatchControls(450, timeout: TimeSpan.FromMilliseconds(180));
        using var attached = Open(controls.Name, Signal.Attached);
        using var player = Open(controls.Name, Signal.Ready);
        using var bus = Open(controls.Name, Signal.Bus);
        using var denied = Open(controls.Name, Signal.BusDenied);
        using var accepted = Open(controls.Name, Signal.BusDone);
        using var rocket = Open(controls.Name, Signal.Event);
        using var launched = Open(controls.Name, Signal.EventDone);
        attached.Set();
        Accept(controls.Name, 720);
        check(controls.Snapshot(true) is { Connected: false }, "A server for another version is not used.");
        Accept(controls.Name, 450);
        check(controls.Snapshot(true) is { Connected: true, Ready: false }, "An empty server cannot start the bus.");
        player.Set();
        check(!controls.Snapshot(false).Ready && controls.Snapshot(true).Ready, "Sign-in and a player are both required.");

        async Task<BackendFailure?> Failure(Task task)
        {
            try { await task; return null; }
            catch (BackendException e) { return e.Failure; }
        }

        var command = controls.RunAsync(HostAction.StartBus, default);
        check(bus.WaitOne(0) && !rocket.WaitOne(0), "The bus request only reaches its own signal.");
        denied.Set();
        check(await Failure(command) == BackendFailure.EventStateConflict && controls.Snapshot(true).BusResult == null,
            "A denied command can be retried.");
        command = controls.RunAsync(HostAction.StartBus, default);
        check(bus.WaitOne(0) && !denied.WaitOne(0), "A retry clears an old rejection.");
        accepted.Set();
        await command;
        check(await Failure(controls.RunAsync(HostAction.StartEvent, default)) == BackendFailure.EventUnavailable
            && !rocket.WaitOne(0), "Timeout withdraws an unconsumed request.");
        command = controls.RunAsync(HostAction.StartEvent, default);
        check(rocket.WaitOne(0) && (await command).Contains("Waiting"), "A claimed command is never automatically resent.");
        launched.Set();
        check(controls.Snapshot(true).EventResult!.Contains("event start command"), "A delayed response replaces the pending result.");

        using var extended = new MatchControls(450, new(MatchPlaylist.Duos), timeout: TimeSpan.FromMilliseconds(120));
        using var hello = Open(extended.Name, Signal.Attached);
        using var joined = Open(extended.Name, Signal.Ready);
        using var request = Open(extended.Name, Signal.Request);
        using var acceptedExtra = Open(extended.Name, Signal.Accepted);
        Accept(extended.Name, 450);
        hello.Set();
        joined.Set();
        check(await Failure(extended.RunAsync(HostAction.StartEvent, default, new MatchRules())) == BackendFailure.InvalidRequest,
            "Event commands reject unrelated rule changes.");
        var skip = extended.RunAsync(HostAction.SkipZone, default);
        check(request.WaitOne(0) && (await skip).Contains("Waiting"), "Claimed extended requests stay pending.");
        check(await Failure(extended.RunAsync(HostAction.RestartRound, default)) == BackendFailure.EventStateConflict
            && !request.WaitOne(0), "Unconfirmed storm commands cannot be overwritten by restart.");
        acceptedExtra.Set();
        check(!extended.Snapshot(true).Pending, "A late confirmation releases the extended controls.");
        check(await Failure(extended.RunAsync(HostAction.ClearBuilds, default)) == BackendFailure.EventUnavailable
            && !request.WaitOne(0), "An unclaimed clear-builds request is withdrawn.");

        using (var showtime = new MatchControls(730, new(MatchPlaylist.EventTeams)))
            check(showtime.Snapshot(true).Setup?.Playlist == MatchPlaylist.EventTeams, "7.30 offers the concert playlist.");
        using (var reels = new MatchControls(1130, new(MatchPlaylist.EventTeams)))
            check(reels.Snapshot(true).Setup?.Playlist == MatchPlaylist.EventTeams, "11.30 offers the Risky Reels playlist.");
        using (var device = new MatchControls(1261, new(MatchPlaylist.EventTeams)))
            check(device.Snapshot(true).Setup?.Playlist == MatchPlaylist.EventTeams, "12.61 offers The Device playlist.");
        using (var teams = new MatchControls(1040, new(MatchPlaylist.EventTeams)))
            check(teams.Snapshot(true).Setup?.Playlist == MatchPlaylist.EventTeams, "10.40 offers 50v50.");
        bool refused = false;
        try { using var other = new MatchControls(720, new(MatchPlaylist.EventTeams)); }
        catch (BackendException) { refused = true; }
        check(refused, "Versions without an event playlist refuse it.");
    }
}
