using System.Text.RegularExpressions;
using LiveNite.Core;

namespace LiveNite.Backend.PrivateServer;

public enum ReportLevel { Good, Note, Problem }
public sealed record ReportLine(ReportLevel Level, string Text);

// Reads the log of one match and says in plain words what the event did and whether anything went wrong.
public static partial class MatchReport
{
    // A step of an event that waits for something writes the same line over and over. Loading writes many
    // similar lines too, but only for a few seconds.
    private const int StuckSeconds = 60, StuckLines = 300;

    // Logs from before version 1.0.77 say LaunchRocket for every event.
    private static bool Pressed(string text) => text.Contains("StartEvent - ") || text.Contains("LaunchRocket - ");

    public static ReportLine[] Read(IEnumerable<string> log, VersionInfo version, bool hosting = true, bool playing = true)
    {
        var steps = version.Steps.Where(step => step.InPlayersGame ? playing : hosting)
            .Select(step => (step.Name, Line: new Regex(step.Line))).ToArray();
        var seen = new bool[steps.Length];
        var repeats = new Dictionary<string, (int Lines, int Seconds, string Last, string Text)>();
        var crashes = new List<string>();
        string? refused = null;
        bool ready = false, started = false;
        foreach (var line in log)
        {
            if (!Entry().IsMatch(line)) continue;
            string time = line[..8], text = line[9..];
            if (text.StartsWith("[controls]"))
            {
                if (text.Contains("server connected")) ready = true;
                // A restarted match begins again from nothing.
                else if (text.Contains("RestartRound - The server requested"))
                {
                    Array.Clear(seen);
                    repeats.Clear();
                    started = false;
                    refused = null;
                }
                else if (Pressed(text) && (text.Contains(" - The server sent") || text.Contains(" - The server called"))) started = true;
                else if (Pressed(text)) refused = text[(text.IndexOf(" - ") + 3)..];
            }
            else if (text.StartsWith("[error]") || text.StartsWith("[session]") && text.Contains("crashed"))
                crashes.Add(text.StartsWith("[error]") ? "LiveNite stopped the match because of an error. The log has the details." : text["[session] ".Length..]);
            else if (text.Contains("Fatal error!"))
                crashes.Add(text.StartsWith("[server]") ? "The game server crashed." : "Fortnite crashed.");
            if (text.Contains("LiveNite: the event has started")) started = true;
            for (int i = 0; i < steps.Length; i++)
                if (!seen[i] && steps[i].Line.IsMatch(text)) seen[i] = true;

            // Waiting on the starting island also repeats lines, so count from the start of the event.
            if (hosting && !started || !text.StartsWith("[server]") && !text.StartsWith("[client]")) continue;
            var key = Digits().Replace(text.Length > 240 ? text[..240] : text, "#");
            var (lines, seconds, last, first) = repeats.GetValueOrDefault(key, (0, 0, "", text));
            repeats[key] = (lines + 1, last == time ? seconds : seconds + 1, time, first);
        }

        var report = new List<ReportLine>();
        void Add(ReportLevel level, string text) => report.Add(new(level, text));
        started |= hosting && Array.IndexOf(seen, true) >= 0;
        if (hosting && !ready) Add(ReportLevel.Problem, "The game server did not finish starting.");
        if (hosting && ready && version.Key != null && !started)
            Add(refused == null ? ReportLevel.Note : ReportLevel.Problem, refused == null ? $"{version.Event} was not started."
                : $"{version.Event} did not start. {refused}");
        if (started) Add(ReportLevel.Good, $"{version.Event} started");
        if (started || !hosting)
        {
            int reached = Array.LastIndexOf(seen, true);
            for (int i = 0; i <= reached; i++)
                Add(seen[i] ? ReportLevel.Good : ReportLevel.Problem, seen[i] ? steps[i].Name : $"This did not happen: {steps[i].Name}");
            // The match may simply have ended first, so this is not called a problem.
            if (hosting && reached + 1 < steps.Length)
                Add(ReportLevel.Note, $"Not reached before the match ended: {string.Join(" · ", steps[(reached + 1)..].Select(step => step.Name))}");
        }
        var stuck = repeats.Values.Where(item => item.Lines >= StuckLines && item.Seconds >= StuckSeconds).OrderByDescending(item => item.Lines).ToArray();
        foreach (var item in stuck)
            Add(ReportLevel.Problem, $"Something kept repeating for about {Math.Max(1, (int)Math.Round(item.Seconds / 60.0))} min: {Short(item.Text)}");
        foreach (var crash in crashes.Distinct()) Add(ReportLevel.Problem, crash);
        if (stuck.Length == 0 && crashes.Count == 0 && (ready || !hosting)) Add(ReportLevel.Good, "Nothing crashed or got stuck");
        return [.. report];
    }

    private static string Short(string text) => text.Length > 160 ? text[..160] + "…" : text;

    // "23:57:59 [server] …", as the session writes it.
    [GeneratedRegex(@"^\d\d:\d\d:\d\d \[\w+\] ")]
    private static partial Regex Entry();
    [GeneratedRegex(@"\d+")]
    private static partial Regex Digits();
}