using LiveNite.Backend.PrivateServer;
using LiveNite.Core;

// The summary LiveNite writes after a match, from logs like the ones real matches leave.
internal static class MatchReportChecks
{
    public static void Run(Action<bool, string> check, string scratch)
    {
        string Server(string time, string text) => $"{time} [server] [12/16/26-{time}] LogDev: LiveNite: {text}";
        const string ready = "23:55:55 [controls] Headless server connected.", go = "23:57:59 [controls] StartEvent - The server sent the event start command.";
        var vault = Versions.For("8.51");
        string[] finished = [ready, go, Server("23:57:59", "the vault is ready, 6 pillars"), Server("23:59:18", "the vault vote is over, pillar 1 Pillar_Grappler won after 78 s"),
            Server("23:59:18", "ending started true"), Server("23:59:38", "20 s after the vote, eruption loaded true"),
            Server("00:00:09", "Retail Row is destroyed, 1049 things now solid, 64 old items cleared"), Server("00:00:26", "Polar Peak is destroyed, 18 things now solid, 0 old items cleared"),
            Server("00:00:48", "Tilted Towers is destroyed, 2062 things now solid, 194 old items cleared"), Server("00:01:18", "ruins of Tilted Towers shown true, 13 of 13 pieces, 0 old levels not found"),
            "00:09:50 [player] 23:59:18 the vote is over, waiting for the vault is off"];
        var report = MatchReport.Read(finished, vault);
        check(report.Length == vault.Steps.Length + 2 && report.All(line => line.Level == ReportLevel.Good), "A finished event has a clean summary.");
        check(MatchReport.Read(finished[..^1], vault).Single(line => line.Level != ReportLevel.Good) is { Level: ReportLevel.Problem } missing
            && missing.Text.Contains("The vault's sound was kept off"), "A step that was skipped is reported.");
        check(MatchReport.Read(finished[..^1], vault, playing: false).All(line => line.Level == ReportLevel.Good), "A server on its own has no player's game to check.");
        check(MatchReport.Read(finished[..4], vault) is var early && early.All(line => line.Level != ReportLevel.Problem)
            && early.Single(line => line.Level == ReportLevel.Note).Text.Contains("Retail Row was destroyed"), "Ending a match early is not a problem.");

        var waiting = Enumerable.Range(0, 600).Select(i => $"00:{i / 60:00}:{i % 60:00} [client] LogScript: Warning: Attempted to access index {i} from array of length 0");
        check(MatchReport.Read([.. finished, .. waiting], vault).Single(line => line.Level == ReportLevel.Problem).Text.Contains("repeating for about 10 min"), "A wait that never ends is reported.");
        check(MatchReport.Read([ready, .. waiting, go], Versions.For("5.30")).All(line => line.Level == ReportLevel.Good), "Repeats before the event are ignored.");
        var loading = Enumerable.Range(0, 5000).Select(i => $"00:00:{i / 1000:00} [server] LogLoot: Failed to find row {i}");
        check(MatchReport.Read([.. finished, .. loading], vault).All(line => line.Level == ReportLevel.Good), "A burst while loading is not a stuck wait.");

        check(MatchReport.Read([ready], vault).Any(line => line.Level == ReportLevel.Note && line.Text == "The Unvaulting was not started."), "A match without its event says so.");
        check(MatchReport.Read([ready, "23:57:00 [controls] LaunchRocket - The event is unavailable."], vault).Any(line => line.Level == ReportLevel.Problem), "A refused event is reported.");
        check(MatchReport.Read([.. finished, "00:10:00 [controls] RestartRound - The server requested a fresh round."], vault).Any(line => line.Text.EndsWith("was not started.")), "A restarted match starts a new summary.");
        check(MatchReport.Read([ready, "00:10:00 [session] The game server crashed, so the match ended."], Versions.Other).Single() is { Level: ReportLevel.Problem }, "A crash is reported.");
        check(MatchReport.Read(["00:10:00 [session] Fortnite closed."], vault, hosting: false).Single() is { Level: ReportLevel.Good }, "A guest is not told about the host's part.");

        foreach (var number in new[] { "4.5", "5.30", "5.41", "6.21", "7.20", "7.30", "8.51", "9.40", "9.41", "10.40", "11.30", "12.41", "12.61" })
            check(Versions.For(number).Key != null, $"{number} has its own entry.");

        var logs = new SessionLogs(Path.Combine(scratch, "report-home"));
        Directory.CreateDirectory(logs.Folder);
        string Name(int day) => Path.Combine(logs.Folder, $"session-202601{day:00}-101500-{Guid.NewGuid():N}.log");
        check(logs.LastReport() == null, "There is no summary before the first match.");
        File.WriteAllLines(Name(1), [.. finished, .. SessionLogs.Summarize("Fortnite 8.51 · 1 Jan, 10:15", report).Select(line => $"00:10:00 [report] {line}")]);
        File.WriteAllLines(Name(2), finished);
        check(logs.LastReport() is { Title: "Fortnite 8.51 · 1 Jan, 10:15" } read && read.Lines.SequenceEqual(report), "The last finished match is shown while another one runs.");
    }
}