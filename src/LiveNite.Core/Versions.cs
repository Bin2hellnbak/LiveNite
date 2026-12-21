namespace LiveNite.Core;

// Update by hand as events are played. Unknown means nobody has tried the event yet. Broken means it was tried and does not work.
public enum EventStatus { PerfectlyWorks, MostlyWorks, PartlyWorks, BarelyWorks, Broken, Unknown }

public enum StormRule { Normal, LeavesWithEvent, AlwaysAway }

// Something the event does, in order, and the words in the match log that show it happened.
public sealed record EventStep(string Name, string Line)
{
    // Written by LiveNite.Client.dll in the player's own game, not by the server.
    public bool InPlayersGame { get; init; }
}

// Everything LiveNite's app does differently for one version. Event is the name shown everywhere in the app.
public sealed record VersionInfo(string Event, string? Key = null, DateOnly Date = default)
{
    public EventStatus Status { get; init; } = EventStatus.Unknown;
    // The name of the event's own playlist. The event does not play in the other playlists.
    public string? Playlist { get; init; }
    // Also offers 50v50. The event plays in every playlist.
    public bool TeamPlaylist { get; init; }
    public StormRule Storm { get; init; }
    // The event follows Fortnite's calendar, which the game server and every player read once when they
    // start. Its time has to be set before the session starts.
    public bool FromCalendar { get; init; }
    // The timer sets Fortnite's calendar, which also runs the countdown in the game. Pressing Start does not change it.
    // The other versions count down in the game server, from the first player who joins.
    public bool TimerFromCalendar { get => field || FromCalendar; init; }
    // The lobby camera can switch the lights on before the Season 5 lobby set has started, leaving the
    // lobby dark until another tab is opened. LiveNite.Client.dll shows the camera again.
    public bool RelightsLobby { get; init; }
    // With Random chosen, the prompt while skydiving names another glider than the one the player has.
    // LiveNite.Client.dll gives it the right one. 5.41 and 6.21 get this with RelightsLobby.
    public bool NamesGlider { get; init; }
    // The vault's sound can start again after the event and mute the rest of the match.
    // LiveNite.Client.dll keeps it from starting once the vote is over.
    public bool QuietsVault { get; init; }
    // Epic streamed the film while the event ran, so the game has no copy of it.
    // LiveNite.Client.dll plays the player's own video on the big screen instead.
    public bool ShowsFilm { get; init; }
    // The End finished on a lobby screen that showed only the black hole, and Epic's servers sent everyone there.
    // LiveNite.Client.dll switches the player's lobby to it once the film has faded to black.
    public bool ShowsBlackHole { get; init; }
    // Where LiveNite.Client.dll writes what it did. It becomes part of the match log.
    public string? PlayerLog { get; init; }
    // What the summary after a match looks for.
    public EventStep[] Steps { get; init; } = [];
}

// The one place for what each version needs. A version that is not here plays as a normal match.
// The game server's half is in tools/HeadlessServer/LiveNiteVersions.h.
public static class Versions
{
    public static readonly VersionInfo Other = new("Standard match");

    private static readonly VersionInfo FinalShowdown = new("The Final Showdown", "final-showdown", new(2019, 7, 20))
    {
        Status = EventStatus.PerfectlyWorks,
        Storm = StormRule.LeavesWithEvent,
        Steps = [new("Volcano changes planned", @"scheduled [1-9]\d* volcano changes"), new("Volcano changed", @"volcano \S+ (shown|hidden)")]
    };

    private static readonly Dictionary<int, VersionInfo> all = new()
    {
        [450] = new("Rocket Launch (Blast Off)", "blast-off", new(2018, 6, 30)) { Status = EventStatus.PerfectlyWorks, TimerFromCalendar = true, NamesGlider = true },
        [530] = new("Crack Closure", "crack-closure", new(2018, 8, 24)) { Status = EventStatus.PerfectlyWorks },
        [541] = new("The Cube Sinking", "cube-sinking", new(2018, 9, 19))
        {
            Status = EventStatus.PerfectlyWorks,
            FromCalendar = true,
            RelightsLobby = true,
            Steps = [new("Every game read the new time", "asked every game to read the calendar again")]
        },
        [621] = new("Butterfly Event", "butterfly", new(2018, 11, 4))
        {
            Status = EventStatus.PerfectlyWorks,
            RelightsLobby = true,
            PlayerLog = "client-butterfly.log",
            Steps =
            [
                new("The Cube cracked", "the Cube is cracking"),
                new("The butterfly started", "started Butterfly true"),
                new("The Cube and the portal left", "the Cube and the portal are gone"),
                new("The new lake took over", @"new lake shown true, (\d+) of its \1 pieces shown")
            ]
        },
        [710] = new("New Year 2019", "new-year-2019", new(2018, 12, 31)),
        [720] = new("Ice Storm", "ice-storm", new(2019, 1, 19))
        {
            Status = EventStatus.PerfectlyWorks,
            Steps = [new("Night fell", "Ice Storm night, clock true"), new("The ice monsters arrived", "the Ice Storm is over, sending monsters")]
        },
        [730] = new("Marshmello (Showtime)", "showtime", new(2019, 2, 2))
        {
            Status = EventStatus.PerfectlyWorks,
            Playlist = "Party at Pleasant Park",
            Steps = [new("The concert got its start time", @"concert start time \d")]
        },
        [851] = new("The Unvaulting", "unvaulting", new(2019, 5, 4))
        {
            Status = EventStatus.PerfectlyWorks,
            QuietsVault = true,
            PlayerLog = "client-vault.log",
            Steps =
            [
                new("The vault opened", "the vault is ready"),
                new("The vote finished", "the vault vote is over"),
                new("Everyone was sent back up", "ending started true|the vault went on by itself"),
                new("The vault's sound was kept off", "the vote is over, waiting for the vault is off") { InPlayersGame = true },
                new("The volcano was ready to erupt", "eruption loaded true"),
                new("Retail Row was destroyed", "Retail Row is destroyed"),
                new("Polar Peak was destroyed", "Polar Peak is destroyed"),
                new("Tilted Towers was destroyed", "Tilted Towers is destroyed"),
                new("All the ruins are in place", @"ruins of Tilted Towers shown true, (\d+) of \1 pieces")
            ]
        },
        [940] = FinalShowdown,
        [941] = FinalShowdown,
        [1040] = new("The End (Chapter 1)", "the-end-chapter-1", new(2019, 10, 13))
        {
            Status = EventStatus.PerfectlyWorks,
            TeamPlaylist = true,
            ShowsBlackHole = true,
            PlayerLog = "client-theend.log",
            Steps =
            [
                new("The rocket stood in Dusty Depot", "the rocket is standing"),
                new("The light beam rose over the rocket", "the light beam over the rocket is on true"),
                new("The alarm sounded", "sounded the launch alarm"),
                new("The rocket lifted off", "the rocket lifted off"),
                new("The old meteor was removed", "removed the original meteor"),
                new("The black hole lobby was sent to every game", "black hole lobby set for the end of the event, sent to every game true"),
                new("Everyone was sent back to the lobby", "sent every player back to the lobby true"),
                new("The lobby showed only the black hole", "the lobby shows the black hole true") { InPlayersGame = true }
            ]
        },
        [1130] = new("Star Wars: Live at Risky Reels", "risky-reels", new(2019, 12, 14))
        {
            // The hosts were live performers, and players bring their own film.
            Status = EventStatus.MostlyWorks,
            Playlist = "Live at Risky Reels",
            ShowsFilm = true,
            PlayerLog = "client-film.log",
            Steps =
            [
                new("The show began", "Risky Reels part 1"),
                new("Voting opened", "voting opened"),
                new("An answer won the vote", "winning answer [1-9]"),
                new("The film part began", "Risky Reels part 3"),
                new("Lightsabers were handed out", "lightsaber chest found true unlocked (true|false) opened true"),
                new("The show finished", "Risky Reels is over")
            ]
        },
        [1131] = new("New Year 2020", "new-year-2020", new(2019, 12, 31)),
        [1241] = new("Travis Scott (Astronomical)", "astronomical", new(2020, 4, 23))
        {
            Status = EventStatus.PerfectlyWorks,
            Storm = StormRule.AlwaysAway,
            Steps = [new("Weapons were put away", "LiveNite: locked weapons"), new("Weapons came back", "LiveNite: unlocked weapons")]
        },
        [1261] = new("The Device", "device", new(2020, 6, 15))
        {
            Status = EventStatus.MostlyWorks,
            Playlist = "The Device",
            Steps =
            [
                new("The clock counted down", @"Device clock set to \d+ seconds, sent to every game true"),
                new("Weapons were put away", "LiveNite: locked weapons")
            ]
        },
        [1460] = new("The Devourer of Worlds", "devourer-of-worlds", new(2020, 12, 1))
    };

    public static VersionInfo ForCode(int code) => all.GetValueOrDefault(code, Other);
    public static VersionInfo For(string version) => ForCode(LegacyBuilds.Code(version));
    public static VersionInfo For(BuildIdentity id) => id.Changelist > 0 ? For(id.Version) : Other;
}