using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace LiveNite.Backend.PrivateServer;

// Finds, tidies and shares the log written for each match.
public sealed partial class SessionLogs(string dataDirectory)
{
    public const int Kept = 10;
    // Chat apps commonly refuse attachments around 10 MB.
    private const long ZipAbove = 8 * 1024 * 1024;

    public string Folder { get; } = Path.Combine(dataDirectory, "Logs");

    public string? Latest => All().FirstOrDefault();

    // The names start with the time, so sorting them by name sorts them by age.
    private IEnumerable<string> All() => !Directory.Exists(Folder) ? [] : Directory.EnumerateFiles(Folder, "session-*.log")
        .Where(path => SessionName().IsMatch(Path.GetFileName(path)))
        .OrderByDescending(Path.GetFileName, StringComparer.Ordinal);

    public void RemoveOld()
    {
        foreach (var path in All().Skip(Kept).ToArray())
        {
            try { File.Delete(path); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    // Writes a copy of the latest log without personal details, and returns its path.
    public string? Share(string playerName)
    {
        if (Latest is not { } source) return null;
        var text = new StringBuilder(Read(source));
        var failure = new FileInfo(Path.Combine(dataDirectory, "last-error.txt"));
        if (failure.Exists && failure.LastWriteTimeUtc >= File.GetCreationTimeUtc(source))
            text.AppendLine().AppendLine("Last LiveNite error").AppendLine(Read(failure.FullName));

        var folder = Path.Combine(Folder, "Shared");
        if (Directory.Exists(folder))
            foreach (var old in Directory.EnumerateFiles(folder, "LiveNite log *")) File.Delete(old);
        Directory.CreateDirectory(folder);
        var stamp = Path.GetFileName(source)["session-".Length..][..15];
        var target = Path.Combine(folder, $"LiveNite log {stamp}.txt");
        File.WriteAllText(target, Clean(text.ToString(), playerName, Environment.UserName, Environment.MachineName));
        if (new FileInfo(target).Length <= ZipAbove) return target;

        var zip = Path.ChangeExtension(target, ".zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            archive.CreateEntryFromFile(target, Path.GetFileName(target));
        File.Delete(target);
        return zip;
    }

    // Added to the end of a log when its match ends.
    internal static IEnumerable<string> Summarize(string title, ReportLine[] report)
        => report.Select(line => $"{line.Level}: {line.Text}").Prepend($"Summary: {title}");

    // The summary of the last match that has one. A match still running has none yet.
    public (string Title, ReportLine[] Lines)? LastReport()
    {
        foreach (var path in All().Take(3))
        {
            string[] lines;
            try { lines = ReadEnd(path); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { continue; }
            string? title = null;
            var report = new List<ReportLine>();
            foreach (var line in lines)
            {
                if (ReportEntry().Match(line) is not { Success: true } entry) continue;
                var text = entry.Groups[2].Value;
                if (entry.Groups[1].Value == "Summary") title = text;
                else report.Add(new(Enum.Parse<ReportLevel>(entry.Groups[1].Value), text));
            }
            if (title != null) return (title, [.. report]);
        }
        return null;
    }

    private static string[] ReadEnd(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        stream.Position = Math.Max(0, stream.Length - 32 * 1024);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
    }

    internal static IEnumerable<string> ReadLines(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line) yield return line;
    }

    // A running match still has its log open for writing.
    private static string Read(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    internal static string Clean(string text, string playerName, string userName, string machineName)
    {
        text = UserFolder().Replace(text, "$1[user]");
        text = ComputerLine().Replace(text, "$1[hidden]");
        text = Address4().Replace(text, match => match.Value is "0.0.0.0" || match.Value.StartsWith("127.") ? match.Value : "[address]");
        text = Address6().Replace(text, "[address]");
        // The game shortens some names, so these can't be matched to a player.
        text = Sender().Replace(text, "sender=[player]");

        // Fortnite writes every account as MCP:name, which covers friends as well as this player.
        var names = Account().Matches(text).Select(match => match.Groups[1].Value).Append(playerName)
            .Where(name => name.Length > 0 && !name.Equals("LiveNiteHost", StringComparison.OrdinalIgnoreCase)
                && !name.Equals("Player", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        for (int index = 0; index < names.Length; index++)
        {
            var name = Regex.Escape(names[index]);
            // Very short names also appear inside ordinary text, so only replace those where a name is expected.
            var pattern = names[index].Length < 3 ? $@"(?<=MCP:|[Nn]ame[=(]\[?|user[=(]|UserId=\[|player \[?){name}(?![A-Za-z0-9])"
                : $"(?<![A-Za-z0-9]){name}(?![A-Za-z0-9])";
            text = Regex.Replace(text, pattern, $"[player {index + 1}]", RegexOptions.IgnoreCase);
        }
        if (machineName.Length > 3)
            text = Regex.Replace(text, $"(?<![A-Za-z0-9]){Regex.Escape(machineName)}(?![A-Za-z0-9])", "[computer]", RegexOptions.IgnoreCase);
        if (userName.Length > 3)
            text = Regex.Replace(text, $"(?<![A-Za-z0-9]){Regex.Escape(userName)}(?![A-Za-z0-9])", "[user]", RegexOptions.IgnoreCase);
        return text.Replace("lawinserver", "backend", StringComparison.OrdinalIgnoreCase);
    }

    [GeneratedRegex(@"^\d\d:\d\d:\d\d \[report\] (Summary|Good|Note|Problem): (.+)$")]
    private static partial Regex ReportEntry();
    [GeneratedRegex(@"^session-\d{8}-\d{6}-[0-9a-f]{32}\.log$")]
    private static partial Regex SessionName();
    [GeneratedRegex(@"([A-Za-z]:[\\/]+Users[\\/]+)[^\\/""'<>|\r\n]+", RegexOptions.IgnoreCase)]
    private static partial Regex UserFolder();
    [GeneratedRegex(@"(LogInit: (?:Display: )?(?:Computer|User): )[^\r\n]+")]
    private static partial Regex ComputerLine();
    [GeneratedRegex(@"(?<![\d.])(?:(?:25[0-5]|2[0-4]\d|1?\d?\d)\.){3}(?:25[0-5]|2[0-4]\d|1?\d?\d)(?![\d.])")]
    private static partial Regex Address4();
    [GeneratedRegex(@"\b(?:fe80|f[cd][0-9a-f]{2}|2[0-9a-f]{3}):[0-9a-f:]*:[0-9a-f]+", RegexOptions.IgnoreCase)]
    private static partial Regex Address6();
    [GeneratedRegex(@"\bsender=\S+")]
    private static partial Regex Sender();
    [GeneratedRegex(@"MCP:([A-Za-z0-9]{1,40})(?![A-Za-z0-9])")]
    private static partial Regex Account();
}
