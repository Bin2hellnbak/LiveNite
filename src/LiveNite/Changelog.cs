namespace LiveNite;

// What players see once after an update. Write an entry only when a version is about to be published. It covers
// everything since the last published one. Test builds get none.
// Prepare-Release.ps1 refuses to package a version that has none.
internal sealed record Change(string Title, string Detail = "");
internal sealed record ChangeGroup(string Title, string Glyph, Change[] Changes);

// Events are LiveEvent keys. They are shown as pictures at the top. Only list an event that did not work at
// all before. Improvements to one that already worked go in the groups.
internal sealed record Changelog(string Version, string[] Events, ChangeGroup[] Groups)
{
    public static readonly Changelog[] All =
    [
        new("1.0.69", ["showtime", "risky-reels"],
        [
            new("Live events", "\uE7F4",
            [
                new("Marshmello in 7.30", "Pick the Party at Pleasant Park playlist, head to the stage and start the concert."),
                new("Star Wars in 11.30", "Pick the Live at Risky Reels playlist to watch the Falcon land, vote, and fight with the lightsaber color you chose. The hosts were live performers, so they are missing."),
                new("Your own video on the big screen", "Epic streamed the 11.30 film live, so the game has no copy. Choose a video on the Play page and it plays there instead."),
                new("A better Butterfly in 6.21", "The portal shows in the sky, you can float around inside the white place, and you come back to the new Leaky Lake with its own loot."),
                new("The Unvaulting vote in 8.51", "Hits on the pillars now count as votes. When an item wins, you fly back up and the volcano erupts."),
                new("Clearer event statuses", "Events now go from Perfectly works down to Broken. Events nobody has tried yet say Unknown instead of Broken.")
            ]),
            new("Fixes", "\uE90F",
            [
                new("Chests and dropped items leave their loot on the ground in 11.30"),
                new("Your skin shows in the lobby and locker in 11.30"),
                new("The prompt to deploy your glider names the right glider in 5.41 and 6.21")
            ])
        ]),
        new("1.0.51", ["crack-closure", "cube-sinking", "final-showdown"],
        [
            new("Live events", "\uE7F4",
            [
                new("Ice monsters in 7.20", "They arrive in waves after the Ice Storm, and the sky now turns dark for the event."),
                new("Bare hands in 12.41", "Clicking no longer swings a hidden pickaxe while your hands are empty during Astronomical."),
                new("See which events work", "Every event shows its status, and you can filter the list by it.")
            ]),
            new("Playing together", "\uE716",
            [
                new("Run server only", "Host a match on one PC without opening Fortnite there, then join from another."),
                new("Emotes for two in 12.41", "Walk up to a friend doing High Five and join in."),
                new("Storm switch", "Turn the storm off before a match or during it.")
            ]),
            new("Your profile", "\uE77B",
            [
                new("Game settings and keys", "Set your sensitivity, sound and key bindings once and use them in every version."),
                new("Locker pictures", "Equipped items now show their picture."),
                new("Random works in Season 5 and later", "Random skins, gliders, contrails, music and loading screens no longer turn into the default.")
            ]),
            new("The app", "\uE771",
            [
                new("Clearer Play page", "See your playlist at a glance, and which options lock once you start."),
                new("Remembers its window", "LiveNite opens where you left it, at the same size."),
                new("Progress on the taskbar", "The icon fills up while LiveNite is working."),
                new("Copy latest log", "Send a match log to a friend from Diagnostics. Player names and IP addresses are hidden.")
            ]),
            new("Fixes", "\uE90F",
            [
                new("Signing in no longer fails with a sinum.dll error on some new PCs"),
                new("LiveNite repairs its own files if any go missing or get damaged"),
                new("The locker opens in 12.41"),
                new("Joining a match works in 5.41"),
                new("9.40 starts without an update error and shows your skin"),
                new("The lobby is lit straight away in 5.41 and 6.21"),
                new("Builds newer than 14.60 are no longer blocked")
            ])
        ])
    ];

    private static Version Number(string version) =>
        System.Version.TryParse(version.Split('-')[0], out var number) ? number : new();

    // Everything after the version last seen, up to the one running now.
    public static Changelog[] Between(string seen, string current) =>
        [.. All.Where(entry => Number(entry.Version) > Number(seen) && Number(entry.Version) <= Number(current))];
}