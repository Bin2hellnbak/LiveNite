using LiveNite.Backend.PrivateServer;
using System.Security.Cryptography;
using LiveNite.Backend;
using LiveNite.Core;

if (OperatingSystem.IsWindows() && PrivateServerChecks.RunStandIn(args))
{
    return;
}

if (args.Length is < 1 or > 2)
{
    throw new ArgumentException("Supply a writable scratch directory and optionally the original Fortnite 4.5 folder.");
}

foreach (string version in new[] { "5.30","5.41","6.21","7.10","7.20","7.30","8.51","9.40","11.31","12.41","12.61","14.60" })
{
    var id = LegacyBuilds.Identify($"++Fortnite+Release-{version}-CL-12345678");
    Check(id?.Version == version && LegacyBuilds.EventFor(id).Key != null, $"Event routing for {version}");
}
Check(LegacyBuilds.Identify("++Fortnite+Release-14.61-CL-12345678")?.Version == "14.61"
    && LegacyBuilds.Identify("++Fortnite+Release-20.40-CL-21345678")?.Version == "20.40"
    && LegacyBuilds.EventFor(new("20.40", 21345678)).Key == null, "Any later version can be tried as a normal match.");
Check(LegacyBuilds.Identify("v12.41") == null && LegacyBuilds.Identify("++Fortnite+Release-10.40-CL-12345678") == null,
    "Folder hints and unrecognized Season X clients cannot launch.");
Check(LegacyBuilds.Identify("4.21.0-4629139+++Fortnite+Release-7.10") == new BuildIdentity("7.10", 4629139),
    "Older engine version strings include the changelist before the release.");
Check(LegacyBuilds.EventFor(new("13.20", 12345678)).Key == null, "Ordinary builds have no event timer.");
var scratch = Path.Combine(Path.GetFullPath(args[0]), $"backend-fixture-{Guid.NewGuid():N}");
Directory.CreateDirectory(scratch);
if (Environment.GetEnvironmentVariable("LIVENITE_TEST_1241") is { } concertRoot)
{
    var testHome = Environment.GetEnvironmentVariable("LIVENITE_TEST_CATALOG") ?? scratch;
    var scanner = new BuildInspector(BuildProfile.LoadFortnite45()) { Recorded = new(testHome), CacheDirectory = testHome };
    var pending = await scanner.ReadAsync(concertRoot, default);
    Check(pending is { LayoutMatched:true, Profile.Event.Key:"astronomical" }, $"Detect 12.41. {pending.Error}");
    var imported = await scanner.ImportAsync(concertRoot);
    Check(imported.LayoutMatched && !imported.PendingCatalog, $"Record 12.41 archives. {imported.Error}");
    var scan = await scanner.CheckForLaunchAsync(concertRoot);
    await using var concertHost = new LocalSessionHost(scanner, [], p => new FixtureAdapter(BuildStamp.FromProfile(p)));
    Check(scan.CatalogVerified && concertHost.Assess(scan).Readiness == BuildReadiness.Ready, "12.41 is ready after reloading the catalog.");
}
// Shared logs must not carry personal details, and old ones are tidied away.
{
    var data = Path.Combine(scratch, "logs-home");
    var logs = new SessionLogs(data);
    Check(logs.Latest is null && logs.Share("Tester") is null, "A new installation has no log to share.");
    Directory.CreateDirectory(logs.Folder);
    string LogName(int day) => Path.Combine(logs.Folder, $"session-202601{day:00}-101500-{Guid.NewGuid():N}.log");
    for (int day = 1; day <= 12; day++) File.WriteAllText(LogName(day), $"day {day}");
    File.WriteAllText(Path.Combine(logs.Folder, "session-notes.log"), "mine");
    File.WriteAllText(Path.Combine(logs.Folder, "server-reboot.log"), "server");
    logs.RemoveOld();
    Check(Directory.GetFiles(logs.Folder).Length == 12 && File.ReadAllText(logs.Latest!) == "day 12"
        && !Directory.GetFiles(logs.Folder, "session-20260101-*").Any() && !Directory.GetFiles(logs.Folder, "session-20260102-*").Any()
        && File.Exists(Path.Combine(logs.Folder, "session-notes.log")), "Only match logs older than the newest ten are removed.");
    using (var open = new StreamWriter(LogName(13)))
    {
        open.WriteLine("10:00:00 [client] DisplayName=[Tester] EpicAccountId=[MCP:Tester] then MCP:BestFriend99 joined from 26.14.200.9:7777");
        open.WriteLine(@"10:00:01 [client] C:\Users\Jane Doe\AppData\Local\x and 127.0.0.1 and fe80::1c2d:3e4f at GAMINGRIG");
        open.WriteLine("10:00:02 [login] sender=BEST...ACKET room(lawinserverglobal) bestfriend99 left, MCP: FOnlineChat::Join MCP:LiveNiteHost contestering");
        open.Flush();
        var shared = logs.Share("Tester");
        var text = File.ReadAllText(shared!);
        Check(shared!.EndsWith("LiveNite log 20260113-101500.txt") && text.Contains("10:00:02"), "The log of a running match can be shared.");
        Check(!new[] { "BestFriend99", "26.14.200.9", "Jane", "Doe", "fe80", "lawin", "BEST...", "=[Tester]", "MCP:Tester" }
            .Any(item => text.Contains(item, StringComparison.OrdinalIgnoreCase)), $"A shared log hides names, addresses and the Windows user. {text}");
        Check(text.Contains("127.0.0.1") && text.Contains("FOnlineChat::Join") && text.Contains("LiveNiteHost") && text.Contains("contestering")
            && text.Contains("[player 1]") && text.Contains("[player 2]"), "A shared log stays readable.");
    }
    File.WriteAllText(LogName(14), string.Concat(Enumerable.Repeat("a long line of ordinary log text\n", 300_000)));
    Check(logs.Share("Tester")!.EndsWith(".zip") && Directory.GetFiles(Path.Combine(logs.Folder, "Shared")).Length == 1,
        "A large log is zipped and replaces the previous shared copy.");
}
MatchReportChecks.Run(Check, scratch);
// An update replaces the runtime and leaves everything personal alone.
{
    var home = Path.Combine(scratch, "update-home");
    string Bundle(string name)
    {
        var defaults = Path.Combine(scratch, name);
        foreach (var file in new[] { "LiveNite.Server.dll", "LoginServer/Config/config.ini", "LoginServer/profiles/athena.json",
            name == "old-release" ? "LoginServer/lawinserver.exe" : "LoginServer/BackendServer.exe" })
        {
            var path = Path.Combine(defaults, "Runtime", file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, name);
        }
        File.WriteAllText(Path.Combine(defaults, "runtime.json"),
            """{"components":{"GameServer":{"path":"Runtime\\LiveNite.Server.dll","sha256":"NAME"}},"playerName":"Player"}""".Replace("NAME", name));
        return defaults;
    }
    var personal = new UserData(home);
    personal.Prepare(Bundle("old-release"), "1.0.4");
    Check(personal.ChangesSeen == "1.0.4", "A new player is not shown changes from before they installed.");
    File.Delete(Path.Combine(personal.Data, "changes-seen.txt"));
    var kept = new[] { "library.json", "build-folder.json", "locker.json", "welcome.txt", "Catalogs/build.json",
        "Saved/settings.sav", "Verification/build.cache", "Runtime/LoginServer/profiles/athena.json", "Runtime/LoginServer/Config/config.ini" };
    foreach (var name in kept)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(personal.Data, name))!);
        File.WriteAllText(Path.Combine(personal.Data, name), "mine");
    }
    var settings = Path.Combine(personal.Data, "runtime.json");
    File.WriteAllText(settings, File.ReadAllText(settings).Replace("\"components\"", "\"playerName\": \"Friend\", \"hideQuestObjects\": false, \"components\""));
    var stale = Path.Combine(personal.Data, "Runtime", "LoginServer", "responses", "catalog.json");
    Directory.CreateDirectory(Path.GetDirectoryName(stale)!);
    File.WriteAllText(stale, "old");
    personal.Prepare(Bundle("new-release"), "1.0.5");
    Check(!Directory.Exists(Path.GetDirectoryName(stale)), "An update removes files that are now inside the login server.");
    Check(personal.ChangesSeen == "1.0.4", "Updating from a release without a changelog remembers the old version.");
    var after = File.ReadAllText(settings);
    Check(kept.All(name => File.ReadAllText(Path.Combine(personal.Data, name)) == "mine")
        && after.Contains("Friend") && after.Contains("\"hideQuestObjects\": false"),
        "An update keeps the library, locker, name, settings and saved games.");
    Check(after.Contains("new-release") && File.ReadAllText(Path.Combine(personal.Data, "Runtime", "LiveNite.Server.dll")) == "new-release",
        "An update replaces the game server and its checksum together.");
    Check(Directory.GetFiles(Path.Combine(personal.Data, "Runtime", "LoginServer"), "*.exe").Select(Path.GetFileName).SequenceEqual(["BackendServer.exe"]),
        "An update removes the login server left by earlier releases.");
    var repaired = Path.Combine(personal.Data, "Runtime", "LiveNite.Server.dll");
    File.Delete(repaired);
    personal.Prepare(Path.Combine(scratch, "new-release"), "1.0.5");
    Check(!File.Exists(repaired), "A removed executable stays removed after restart.");
    File.WriteAllText(repaired, "damaged");
    personal.Prepare(Path.Combine(scratch, "new-release"), "1.0.5");
    Check(File.ReadAllText(repaired) == "damaged" && kept.All(name => File.ReadAllText(Path.Combine(personal.Data, name)) == "mine")
        && File.ReadAllText(settings).Contains("Friend"), "Keep evidence and personal files intact.");
    var written = File.GetLastWriteTimeUtc(settings);
    personal.Prepare(Path.Combine(scratch, "new-release"), "1.0.5");
    Check(File.GetLastWriteTimeUtc(settings) == written, "Starting the app changes nothing on the same version.");
    File.WriteAllText(settings, "{ broken");
    personal.Prepare(Path.Combine(scratch, "new-release"), "1.0.5");
    Check(File.ReadAllText(repaired) == "damaged", "A damaged settings file does not stop the app from opening.");
    var manifest = Path.Combine(scratch, "expected.json");
    var components = Enum.GetValues<RuntimeComponent>().ToDictionary(c => c, c =>
    {
        var relative = Path.Combine(c == RuntimeComponent.LoginServer ? @"Runtime\LoginServer" : "Runtime", RuntimeComponentStore.FileNameOf(c));
        var target = Path.Combine(personal.Data, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target, "fixture");
        return new ComponentFile(relative, Convert.ToHexStringLower(SHA256.HashData("fixture"u8)));
    });
    var format = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web);
    format.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
    string FixtureSettings() => System.Text.Json.JsonSerializer.Serialize(new RuntimeSettings { Components = components }, format);
    File.WriteAllText(settings, FixtureSettings());
    File.WriteAllText(manifest, FixtureSettings());
    var checkedStore = new RuntimeComponentStore(home, manifest);
    checkedStore.Load();
    await checkedStore.VerifyAsync(SessionMode.Standalone, default);
    components[RuntimeComponent.GameServer] = components[RuntimeComponent.GameServer] with { Path = @"..\LiveNite.Server.dll" };
    File.WriteAllText(settings, FixtureSettings());
    checkedStore.Load();
    try
    {
        await checkedStore.VerifyAsync(SessionMode.Standalone, default);
        throw new InvalidOperationException("Accepted a redirected game server.");
    }
    catch (BackendException ex) when (ex.Failure == BackendFailure.IntegrityFailure)
    {
        Check(true, "Only the installed manifest can select runtime files.");
    }
}
File.WriteAllText(Path.Combine(scratch, "fixture-client.dat"), "client");
File.WriteAllText(Path.Combine(scratch, "fixture-assets.dat"), "assets");
var profile = new BuildProfile(
    new BuildIdentity("Fixture", 7),
    new EventProfile("Fixture event", new DateOnly(2000, 1, 1), "Fixture runtime") { Key = "fixture-event" },
    "fixture-client.dat", [CatalogFile("fixture-client.dat"), CatalogFile("fixture-assets.dat")]);
var stamp = BuildStamp.FromProfile(profile);
var alternate = BuildStamp.FromProfile(profile with
{
    Files = [.. profile.Files.Select(file => file with { Bytes = file.Bytes + 1 })]
});
Check(stamp == BuildStamp.FromProfile(profile with { Files = profile.Files.Reverse().ToArray() })
    && stamp != alternate, "Catalog identity is stable and distinguishes same-changelist content.");

var fixture = new FixtureAdapter(stamp);
await using var host = new LocalSessionHost(new BuildInspector(profile), [fixture]);
var start = new StartSessionRequest(scratch, SessionMode.PrivateMatch);
Check((await host.InspectAsync(scratch)).Readiness == BuildReadiness.Ready, "Recognised files select the matching runtime.");

File.WriteAllText(Path.Combine(scratch, "fixture-assets.dat"), "alter!");
await ExpectFailureAsync(BackendFailure.IntegrityFailure, async () => await host.StartAsync(start));
Check(fixture.Opened == 0, "Same-length archive corruption prevents runtime startup.");
File.WriteAllText(Path.Combine(scratch, "fixture-assets.dat"), "assets");

var mismatched = new FixtureAdapter(stamp) { WrongSessionIdentity = true };
await using (var rejectingHost = new LocalSessionHost(new BuildInspector(profile), [mismatched]))
{
    await ExpectFailureAsync(BackendFailure.RuntimeProtocolError, async () => await rejectingHost.StartAsync(start));
    Check(mismatched.Engine.Disposed && await rejectingHost.StatusAsync() is null,
        "A failed authority handshake closes the started runtime without publishing it.");
}

var fileReport = await new BuildInspector(profile).InspectAsync(scratch);
await using (var emptyHost = new LocalSessionHost(new BuildInspector(profile), []))
{
    Check(host.Assess(fileReport).Readiness == BuildReadiness.Ready
        && emptyHost.Assess(fileReport).Readiness == BuildReadiness.RuntimeUnavailable,
        "An existing file report can be matched to the configured runtimes.");
}

var verification = new ProgressLog();
var snapshot = await host.StartAsync(start, verification);
Check(verification.Updates.Count > 0 && verification.Updates[^1].Percent == 100,
    "Starting a session reports archive verification through to completion.");
await ExpectFailureAsync(BackendFailure.SessionAlreadyActive, async () => await host.StartAsync(start));
Check((await host.CheckJoinAsync(snapshot.SessionId, stamp)).Compatible
    && !(await host.CheckJoinAsync(snapshot.SessionId, alternate)).Compatible, "Private admission checks the full catalog identity.");

var request = new EventRequest(snapshot.SessionId, Guid.NewGuid(), "fixture-event", EventAction.Trigger, TimeSpan.FromSeconds(20));
await ExpectFailureAsync(BackendFailure.EventStateConflict, async () => await host.ApplyEventAsync(request));
fixture.Engine.BeginMatch();
await ExpectFailureAsync(BackendFailure.InvalidRequest, async () =>
    await host.ApplyEventAsync(request with { AtMatchTime = TimeSpan.FromSeconds(9) }));
fixture.Engine.LoseFirstAcknowledgement = true;
try
{
    await host.ApplyEventAsync(request);
    throw new InvalidOperationException("The fixture did not drop its first acknowledgement.");
}
catch (IOException)
{
}
var receipt = await host.ApplyEventAsync(request);
Check(receipt == await host.ApplyEventAsync(request) && fixture.Engine.Applied == 1
    && fixture.Engine.LastCommand?.AtMatchTime == TimeSpan.FromSeconds(20),
    "A retry uses the same operation ID and engine clock without triggering twice.");
await ExpectFailureAsync(BackendFailure.OperationConflict, async () =>
    await host.ApplyEventAsync(request with { AtMatchTime = TimeSpan.FromSeconds(21) }));
Check((await host.StatusAsync())?.Events.Single().Phase == EventPhase.Scheduled, "Event state comes from the runtime.");
fixture.Engine.CompleteEvent();
await host.ApplyEventAsync(new EventRequest(snapshot.SessionId, Guid.NewGuid(), "fixture-event", EventAction.Reset));
Check((await host.StatusAsync())?.Events.Single().Phase == EventPhase.Ready, "Reset uses the authorised runtime after completion.");

await host.StopAsync(snapshot.SessionId);
Check(fixture.Engine.Disposed && await host.StatusAsync() is null, "Stopping closes the runtime.");

var library = new LibraryStore(scratch);
var firstBuild = Path.Combine(scratch, "first");
var secondBuild = Path.Combine(scratch, "second");
Check((await library.LoadAsync()).Count == 0, "A new library is empty.");
await library.RememberAsync(firstBuild);
await library.RememberAsync(secondBuild);
await library.RememberAsync(firstBuild.ToUpperInvariant() + Path.DirectorySeparatorChar);
Check((await library.LoadAsync()).SequenceEqual([firstBuild, secondBuild], StringComparer.OrdinalIgnoreCase),
    "Importing a known folder moves it to the front without duplicating it.");
Check((await library.ForgetAsync(firstBuild)).SequenceEqual([secondBuild]), "Forgetting a build removes only that folder.");

var movingApp = Path.Combine(scratch, "moving-app");
var outsideBuild = Path.Combine(scratch, "outside");
await new LibraryStore(movingApp).RememberAsync(Path.Combine(movingApp, "inside"));
await new LibraryStore(movingApp).RememberAsync(outsideBuild);
var movedApp = Path.Combine(Directory.CreateDirectory(Path.Combine(scratch, "elsewhere")).FullName, "deeper-app");
Directory.Move(movingApp, movedApp);
Check((await new LibraryStore(movedApp).LoadAsync()).SequenceEqual([outsideBuild, Path.Combine(movedApp, "inside")]),
    "Moving the app keeps builds stored elsewhere and those inside it.");

foreach (var damaged in new[] { "{ not json", "null", "[null]" })
{
    File.WriteAllText(library.CatalogPath, damaged);
    try
    {
        await library.LoadAsync();
        throw new InvalidOperationException("A damaged library loaded without an error.");
    }
    catch (InvalidDataException)
    {
    }
    Check((await library.RememberAsync(firstBuild)).SequenceEqual([firstBuild])
        && Directory.GetFiles(Path.GetDirectoryName(library.CatalogPath)!, "library-damaged-*.json")
            .Any(path => File.ReadAllText(path) == damaged),
        "Importing after library damage starts a new library and keeps the damaged file.");
}

if (OperatingSystem.IsWindows())
{
    var vpn = LanInterface.Create("Famatech Radmin VPN Ethernet Adapter", System.Net.IPAddress.Parse("26.1.2.3"), 8, 24);
    Check(vpn?.Broadcast.ToString() == "26.255.255.255" && vpn.Radmin, "Radmin broadcasts on its own subnet.");
    Check(vpn!.Accepts(System.Net.IPAddress.Parse("26.12.13.14"), 24)
        && !vpn.Accepts(System.Net.IPAddress.Parse("26.12.13.14"), 25)
        && !vpn.Accepts(vpn.Local, 24) && !vpn.Accepts(vpn.Broadcast, 24), "VPN announcements must arrive from another player on the VPN.");
    Check(LanInterface.Create("Ethernet", vpn.Local, 8, 24) == null, "Ordinary adapters cannot advertise on public 26/8.");
    var lan = LanInterface.Create("Wi-Fi", System.Net.IPAddress.Parse("192.168.10.2"), 24, 3);
    Check(lan?.Broadcast.ToString() == "192.168.10.255" && lan.Accepts(System.Net.IPAddress.Parse("192.168.10.5"), 3)
        && !lan.Accepts(System.Net.IPAddress.Parse("192.168.11.5"), 3), "Normal LAN discovery stays on its subnet.");
    var waiting = new RuntimeSnapshot(Guid.NewGuid(), BuildStamp.FromProfile(BuildProfile.LoadFortnite45()),
        SessionMode.PrivateMatch, MatchPhase.Waiting, null, TimeSpan.Zero, 1, [])
        { HostPanel = new HostPanelStatus(true, false, Players: 0) };
    string[] Sent(RuntimeSnapshot snapshot) => System.Text.Encoding.ASCII.GetString(LiveNite.LanDiscovery.Announcement(snapshot,"Alice")!).Split('|');
    string State(RuntimeSnapshot snapshot) => Sent(snapshot)[6];
    Check(Sent(waiting with { HostPanel = waiting.HostPanel with { Setup = new(MatchPlaylist.EventTeams) } })[7] == "3",
        "The announcement says which playlist the host chose.");
    Check(LiveNite.Backend.PrivateServer.ServerPlaylist.For(1261, MatchPlaylist.EventTeams) == "Playlist_Fritter_64"
        && LiveNite.Backend.PrivateServer.ServerPlaylist.For(720, MatchPlaylist.Duos) == "Playlist_Deimos_Duo_Winter"
        && LiveNite.Backend.PrivateServer.ServerPlaylist.For(851, MatchPlaylist.Squads) == "Playlist_DefaultSquad",
        "The lobby gets the playlist the game server runs.");
    var entry = new LiveNite.LanGame("10.0.0.1","Alice","4.5",4159770,"",0,State(waiting));
    Check(entry.Joinable && entry.Status == "Waiting", "An empty host lobby accepts its first guest before island controls are enabled.");
    Check(!(entry with { Status = State(waiting with { Phase = MatchPhase.Starting }) }).Joinable
        && !(entry with { Status = "Round ended" }).Joinable, "Startup and completed rounds stay unavailable.");
    Check((entry with { Status = "Loading" }).Joinable && (entry with { Status = "On the island" }).Joinable,
        "Nearby games allow joining during map load and while the host is on the island.");
    var seasonHost = entry with { Version = "10.40", Changelist = 9380822, Catalog = new string('f',64) };
    var seasonGuest = profile with { Identity = RecordedCatalog.SeasonX };
    Check(seasonHost.JoinMismatch(seasonGuest with { Files = [] }) == null &&
        seasonHost.JoinMismatch(seasonGuest) == null, "10.40 joins before and after recording a different local archive catalog.");
    Check((seasonHost with { Changelist = 9380823 }).JoinMismatch(seasonGuest) != null &&
        (seasonHost with { Version = "10.41" }).JoinMismatch(seasonGuest) != null &&
        seasonHost.JoinMismatch(null) != null, "LAN still rejects a different version, changelist or missing build.");
    var four = BuildProfile.LoadFortnite45();
    Check(entry.JoinMismatch(four) != null && (entry with { Catalog = waiting.Build.CatalogSha256 }).JoinMismatch(four) == null,
        "4.5 still requires its shared catalog.");
    Check(four.Event is { Key: "blast-off" } rocket && rocket.Name == Versions.For("4.5").Event
        && rocket.RuntimeRequirement.Contains($"Start {rocket.Name}") && LegacyBuilds.EventFor(RecordedCatalog.SeasonX).Name == Versions.For("10.40").Event,
        "4.5 and 10.40 use the same event name as the rest of the app.");
    var nightFolder = Path.Combine(scratch, "SeasonX");
    string NightFile(string name) => Path.Combine(nightFolder, name);
    var client = NightFile(RecordedCatalog.Client);
    Directory.CreateDirectory(Path.GetDirectoryName(client)!);
    Directory.CreateDirectory(NightFile("Engine"));
    var archiveFolder = Directory.CreateDirectory(NightFile("FortniteGame/Content/Paks")).FullName;
    File.Copy(Environment.ProcessPath!, client);
    var cacheDir = Path.Combine(scratch, "Verification");
    var nightInspector = new BuildInspector(BuildProfile.LoadFortnite45()) { Recorded = new(scratch), CacheDirectory = cacheDir };
    Check(!(await nightInspector.ImportAsync(nightFolder)).LayoutMatched, "A folder name alone cannot identify a 10.40 build.");
    using (var writer = File.Open(client, FileMode.Append))
        writer.Write(System.Text.Encoding.Unicode.GetBytes("4.23.0-9380822+++Fortnite+Release-10.40"));
    Check(!(await nightInspector.ImportAsync(nightFolder)).LayoutMatched, "Missing Season X chunks block import.");
    var chunk = Path.Combine(archiveFolder, "pakchunk0-WindowsClient.pak");
    File.WriteAllText(chunk, "NightNight");
    File.WriteAllText(Path.Combine(archiveFolder, "pakchunk1-WindowsClient.pak"), "shared");
    Check(!(await nightInspector.InspectAsync(nightFolder)).LayoutMatched, "Inspection cannot create a trust baseline.");
    Check(BuildDiscovery.Find(scratch, default).Contains(nightFolder), "Find a nested build by the actual game executable.");
    Check(BuildDiscovery.Find(nightFolder, default).Single() == nightFolder, "The chosen folder can itself be a build.");
    var preview = await nightInspector.ReadAsync(nightFolder, default);
    Check(preview.LayoutMatched && !preview.CatalogVerified && preview.PendingCatalog
        && preview.Files.Skip(1).All(f => f.State == FileCheckState.SizeMatched), "Quick discovery inventories archives without hashing them.");
    Check(!(await nightInspector.CheckForLaunchAsync(nightFolder)).CatalogVerified, "Discovery alone cannot approve a launch.");
    Check(BuildDiscovery.Download("4.5").AbsoluteUri == "https://fortforge.co.uk/builds/a0e18e8a-6c2f-4259-b514-85dbed080456"
        && BuildDiscovery.HasDownload("43.11") && !BuildDiscovery.HasDownload("99.99")
        && BuildDiscovery.Download("99.99").AbsoluteUri == "https://fortforge.co.uk/builds", "Downloads open the exact FortForge build, or its list when there is none.");
    var extra = Path.Combine(scratch, "custom", "NoEvent");
    Directory.CreateDirectory(Path.Combine(extra, "Engine"));
    Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(extra, RecordedCatalog.Client))!);
    Directory.CreateDirectory(Path.Combine(extra, "FortniteGame", "Content", "Paks"));
    File.WriteAllText(Path.Combine(extra, "FortniteGame", "Content", "Paks", "base.pak"), "test");
    File.Copy(Environment.ProcessPath!, Path.Combine(extra, RecordedCatalog.Client));
    using (var game = File.Open(Path.Combine(extra, RecordedCatalog.Client), FileMode.Append))
        game.Write(System.Text.Encoding.Unicode.GetBytes("++Fortnite+Release-13.37-CL-100"));
    var other = await nightInspector.ReadAsync(extra, default);
    Check(other.LibraryVersion == "13.37" && !other.LayoutMatched && other.Profile == null, "A version without an event is listed but cannot launch.");
    var imported = await nightInspector.ImportAsync(nightFolder);
    Check(imported.LayoutMatched && imported.Profile?.Event.Key == "the-end-chapter-1", "Explicit import selects The End and saves local checksums.");
    var reloaded = new BuildInspector(BuildProfile.LoadFortnite45()) { Recorded = new(scratch), CacheDirectory = cacheDir };
    var warm = await reloaded.CheckForLaunchAsync(nightFolder);
    Check(warm.CatalogVerified && warm.Files[0].State == FileCheckState.HashMatched,
        "Launch always reads the executable even after import.");
    if (OperatingSystem.IsWindows() && new DriveInfo(Path.GetPathRoot(scratch)!) is { DriveType: DriveType.Fixed, DriveFormat: "NTFS" })
    {
        Check(warm.Files.Count(f => f.State == FileCheckState.CachedMatch) == 2,
            "A fresh inspector reuses both unchanged NTFS archive hashes from import.");
        File.SetLastWriteTimeUtc(chunk, DateTime.UtcNow.AddDays(-1));
        var changed = await reloaded.CheckForLaunchAsync(nightFolder);
        Check(changed.CatalogVerified && changed.Files.Count(f => f.State == FileCheckState.CachedMatch) == 1,
            "A metadata change triggers a fresh read of just that archive.");
        var full = await reloaded.InspectAsync(nightFolder, true);
        Check(full.CatalogVerified && full.Files.All(f => f.State == FileCheckState.HashMatched),
            "Explicit verification always checks every byte.");
        File.WriteAllText(Directory.GetFiles(cacheDir, "*.txt").Single(), "invalid");
        var fallback = await reloaded.CheckForLaunchAsync(nightFolder);
        Check(fallback.CatalogVerified && fallback.Files.All(f => f.State == FileCheckState.HashMatched),
            "An unusable cache falls back to SHA-256 verification.");
    }
    var nightCapture = new CaptureOnlyAdapter(BuildStamp.FromProfile(imported.Profile!));
    await using var nightHost = new LocalSessionHost(reloaded, [], _ => nightCapture);
    Check((await nightHost.InspectAsync(nightFolder)).Readiness == BuildReadiness.Ready, "A fresh library resolves the matching Season X runtime.");
    await ExpectFailureAsync(BackendFailure.RuntimeUnavailable, () =>
        nightHost.StartAsync(new(nightFolder, SessionMode.Standalone)));
    Check(nightCapture.Request is { } nightRequest && nightRequest.Build.Identity == RecordedCatalog.SeasonX,
        "Season X handoff never loads Geode data.");
    var originalTime = File.GetLastWriteTimeUtc(chunk);
    File.WriteAllText(chunk, "NightMight");
    File.SetLastWriteTimeUtc(chunk, originalTime);
    Check(!(await reloaded.CheckForLaunchAsync(nightFolder)).CatalogVerified,
        "Same-size edits with a restored write time cannot reuse the old match.");
    await ExpectFailureAsync(BackendFailure.IntegrityFailure, () =>
        nightHost.StartAsync(new(nightFolder, SessionMode.Standalone)));
    Check(!(await reloaded.InspectAsync(nightFolder, true)).CatalogVerified, "A same-size archive change fails verification.");
    File.WriteAllText(Path.Combine(archiveFolder, "extra.pak"), "other");
    Check(!(await reloaded.ImportAsync(nightFolder)).LayoutMatched, "Re-import cannot silently replace an existing baseline.");

    var summaryFile = Path.Combine(scratch, "compatibility-check.txt");
    using (var trace = new LiveNite.Backend.PrivateServer.SeasonXDiagnostics(summaryFile, SessionMode.Standalone))
    {
        trace.Observe("client", "LogHotfixManager: Display: CheckComplete UpdateFailure_HotfixCheck");
        trace.Observe("client", "LogFortUI: Error: OnMatchmakingError NeedUpdate");
        Check(trace.Warning?.Contains("hotfix") == true, "10.40 surfaces the failed hotfix check in session status.");
        trace.Observe("client", "LogHotfixManager: Display: CheckComplete Success_NoChange");
        Check(trace.Warning == null, "A successful retry clears the hotfix warning.");
        trace.Observe("server", "LogPakFile: Warning: Failed to mount pak private-path/pakchunk10_s6-WindowsClient.pak, pak is invalid.");
        Check(trace.Warning?.Contains("pakchunk10_s6-WindowsClient.pak") == true, "A damaged game archive is identified by name.");
    }
    Check(!File.ReadAllText(summaryFile).Contains("private-path") && File.ReadAllText(summaryFile).Contains("NeedUpdate"),
        "The compatibility report omits the local game path and records the Play error.");
    await ControlChecks.RunAsync(scratch, Check);
    PrivateServerChecks.CheckText(Check);
    await PrivateServerChecks.RunAsync(Directory.CreateDirectory(Path.Combine(scratch, "private-server")).FullName, Check);
}

if (args.Length == 2)
{
    var geode = LiveNite.Backend.Fortnite45.GeodeSequence.Read(args[1]);
    Check(geode.World == "Athena_Terrain" && geode.StreamingLevel.EndsWith(".Athena_Gameplay_Geode")
        && geode.SequenceActor == "LevelSequence_LaunchRocket" && geode.SequenceAsset.EndsWith(".LevelSequence_Geode"),
        "Athena's always-loaded Geode world binds the script actor to the original level sequence.");
    Check(geode.Keys.Count == 15 && geode.TicksPerSecond == 24000
        && geode.Keys[0].Tick == 0 && geode.Keys[^1].Tick == 4680000
        && geode.Keys[^1].Name == "Event_PauseSequence", "The event track retains all 15 authored keys.");
    Check(geode.Audio.Name == "LevelSequence_Geode_Audio" && geode.Camera.Name == "CameraShakeShot"
        && geode.AudioSections.Any(section => section.Cue == "Geode_LaunchInitial_Cue")
        && geode.ParticleTracks == 31 && geode.ReplicationCallbacks.Contains("OnRep_ServerWorldSecondsUntilLaunch"),
        "The original sound, camera, particle and server countdown dependencies resolve.");
    Check(geode.AudioSections.Count == 25 && geode.Audio.ParentRange.Start == -36001
        && geode.Camera.ParentRange.Start == 1440000 && geode.Playback.End == 4800001
        && !geode.Playback.IncludeEnd, "Nested clip offsets and exclusive playback boundary are preserved.");

    // Exercise the full hash verification and handoff, stopping before any engine starts.
    var realProfile = BuildProfile.LoadFortnite45();
    var capture = new CaptureOnlyAdapter(BuildStamp.FromProfile(realProfile));
    await using var handoff = new LocalSessionHost(new BuildInspector(realProfile), [capture]);
    await ExpectFailureAsync(BackendFailure.RuntimeUnavailable, async () =>
        await handoff.StartAsync(new StartSessionRequest(args[1], SessionMode.Standalone)));
    Check(capture.Request is not null && await handoff.StatusAsync() is null, "Verified archives reach the adapter without starting a game.");

    File.WriteAllText(Path.Combine(scratch, "geode.json"), System.Text.Json.JsonSerializer.Serialize(
        geode, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine($"Geode metadata in {scratch}");

    await using var production = new LocalSessionHost(new BuildInspector(BuildProfile.LoadFortnite45()), []);
    var installed = await production.InspectAsync(args[1]);
    Check(installed.Build?.Identity.Changelist == 4159770 && installed.Readiness == BuildReadiness.RuntimeUnavailable,
        "The supplied CL 4159770 is recognised and reports that no runtime is configured.");
    await ExpectFailureAsync(BackendFailure.RuntimeUnavailable, async () =>
        await production.StartAsync(new StartSessionRequest(args[1], SessionMode.Standalone)));
    Check(await production.StatusAsync() is null, "An unavailable production runtime cannot create a session.");
}

CatalogFile CatalogFile(string path)
{
    var data = File.ReadAllBytes(Path.Combine(scratch, path));
    return new CatalogFile(path, data.Length, Convert.ToHexString(SHA256.HashData(data)));
}

static void Check(bool passed, string message)
{
    if (!passed)
    {
        throw new InvalidOperationException(message);
    }
    Console.WriteLine($"PASS {message}");
}

static async Task ExpectFailureAsync(BackendFailure failure, Func<Task> work)
{
    try
    {
        await work();
    }
    catch (BackendException error) when (error.Failure == failure)
    {
        Console.WriteLine($"PASS Expected {failure}.");
        return;
    }
    throw new InvalidOperationException($"Expected failure {failure}.");
}

// Progress<T> posts its updates, so record them synchronously instead.
sealed class ProgressLog : IProgress<ScanProgress>
{
    public List<ScanProgress> Updates { get; } = [];
    public void Report(ScanProgress value) => Updates.Add(value);
}

// This adapter exists only inside the development checks and never starts a game.
sealed class FixtureAdapter(BuildStamp stamp) : IGameRuntimeAdapter
{
    public RuntimeDescriptor Descriptor { get; } = new("verified-fixture", stamp, [SessionMode.PrivateMatch]);
    public FixtureSession Engine { get; private set; } = null!;
    public int Opened { get; private set; }
    public bool WrongSessionIdentity { get; init; }

    public Task<IGameRuntimeSession> StartAsync(RuntimeStart start, CancellationToken cancellationToken)
    {
        Opened++;
        Engine = new FixtureSession(WrongSessionIdentity ? start with { SessionId = Guid.NewGuid() } : start);
        return Task.FromResult<IGameRuntimeSession>(Engine);
    }
}

sealed class FixtureSession(RuntimeStart start) : IGameRuntimeSession
{
    private readonly Dictionary<Guid, EventReceipt> receipts = [];
    private readonly Guid matchId = Guid.NewGuid();
    private EventPhase eventPhase = EventPhase.Ready;
    private MatchPhase phase = MatchPhase.Waiting;
    private ulong revision;
    public bool LoseFirstAcknowledgement { get; set; }
    public bool Disposed { get; private set; }
    public RuntimeEventCommand? LastCommand { get; private set; }
    public int Applied => receipts.Count;

    public void BeginMatch()
    {
        phase = MatchPhase.InProgress;
        revision++;
    }

    public void CompleteEvent()
    {
        eventPhase = EventPhase.Completed;
        revision++;
    }

    public Task<RuntimeSnapshot> ReadAsync(CancellationToken cancellationToken) => Task.FromResult(
        new RuntimeSnapshot(start.SessionId, start.Build, start.Mode, phase, matchId, TimeSpan.FromSeconds(10), revision,
            [new RuntimeEventState("fixture-event", eventPhase, EventControls.Trigger | EventControls.Reset)]));

    public Task<EventReceipt> ApplyEventAsync(RuntimeEventCommand command, CancellationToken cancellationToken)
    {
        if (receipts.TryGetValue(command.OperationId, out var previous))
        {
            return Task.FromResult(previous);
        }
        if (command.MatchId != matchId || command.ExpectedPhase != eventPhase)
        {
            throw new InvalidOperationException("The host sent an action for a stale runtime state.");
        }

        LastCommand = command;
        var receipt = new EventReceipt(command.OperationId, command.MatchId, ++revision);
        receipts.Add(command.OperationId, receipt);
        eventPhase = command.Action == EventAction.Reset ? EventPhase.Ready : EventPhase.Scheduled;
        if (LoseFirstAcknowledgement)
        {
            LoseFirstAcknowledgement = false;
            throw new IOException("Fixture acknowledgement was lost.");
        }
        return Task.FromResult(receipt);
    }

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return ValueTask.CompletedTask;
    }
}

sealed class CaptureOnlyAdapter(BuildStamp stamp) : IGameRuntimeAdapter
{
    public RuntimeDescriptor Descriptor { get; } = new("capture-only", stamp, [SessionMode.Standalone]);
    public RuntimeStart? Request { get; private set; }

    public Task<IGameRuntimeSession> StartAsync(RuntimeStart start, CancellationToken cancellationToken)
    {
        Request = start;
        throw new BackendException(BackendFailure.RuntimeUnavailable, "Capture complete. No engine in this test.");
    }
}
