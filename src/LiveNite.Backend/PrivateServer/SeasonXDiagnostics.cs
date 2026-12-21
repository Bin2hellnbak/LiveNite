using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LiveNite.Backend.PrivateServer;

// The support report only contains known event labels, public game archive
// names and HTTP status codes. Never copy request headers, bodies or user IDs.
internal sealed partial class SeasonXDiagnostics : IDisposable
{
    private readonly StreamWriter output;
    private readonly HashSet<int> initialLaunchers = [];
    private bool observedLauncher;
    private bool disposed;
    private string? damaged;
    private bool failedCheck;

    public SeasonXDiagnostics(string path, SessionMode mode)
    {
        output = new StreamWriter(path) { AutoFlush = true };
        Record($"10.40 CL 9380822 / {mode}");
        initialLaunchers = LauncherIds();
        Record(initialLaunchers.Count == 0 ? "Epic launcher not detected at startup" : "Epic launcher already running");
    }

    private static HashSet<int> LauncherIds()
    {
        var result = new HashSet<int>();
        try
        {
            foreach (var process in Process.GetProcessesByName("EpicGamesLauncher"))
            {
                using (process) result.Add(process.Id);
            }
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        return result;
    }

    public void SampleLauncher()
    {
        if (observedLauncher || !LauncherIds().Except(initialLaunchers).Any()) return;
        observedLauncher = true;
        Record("New Epic launcher process observed");
    }

    public string? Warning
    {
        get
        {
            lock (output)
                return damaged != null ? $"Fortnite rejected {damaged}. Restore the matching 10.40 archive and signature from a clean copy."
                    : failedCheck ? "The local hotfix check failed. Check the backend server files and Data/Logs/compatibility report." : null;
        }
    }

    public void Observe(string source, string line)
    {
        if (source == "login")
        {
            if (HttpStatus(line) is { } status) Record(status);
            return;
        }
        if (source == "session")
        {
            if (line is "Starting the game server" or "Starting Fortnite" or "Loading the game server"
                or "Signed in. Press Play in Fortnite to enter the match.") Record(line);
            return;
        }
        if (source is not ("client" or "server")) return;
        if (line.Contains("Failed to mount pak", StringComparison.OrdinalIgnoreCase))
        {
            var match = PakName().Match(line);
            string file = match.Success ? match.Value : "a game archive";
            lock (output) damaged = file;
            Record($"{source} rejected {file}");
        }
        else if (line.Contains("UpdateFailure_HotfixCheck", StringComparison.Ordinal))
        {
            if (source == "client") lock (output) failedCheck = true;
            Record($"{source} hotfix check failed");
        }
        else if (line.Contains("LogHotfixManager:") && line.Contains("CheckComplete") && line.Contains("Success"))
        {
            if (source == "client") lock (output) failedCheck = false;
            Record($"{source} hotfix check succeeded");
        }
        else if (line.Contains("OnMatchmakingError") && line.Contains("NeedUpdate"))
            Record($"{source} Play returned NeedUpdate");
        else if (line.Contains("com.epicgames.launcher:", StringComparison.OrdinalIgnoreCase))
            Record($"{source} log mentioned an Epic launcher URL");
    }

    [GeneratedRegex(@"pakchunk[0-9]{1,4}(?:_s[0-9]{1,4})?-WindowsClient\.pak", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PakName();

    internal static string? HttpStatus(string line)
    {
        if (!line.Contains("ExpressLogger", StringComparison.Ordinal)) return null;
        try
        {
            using var json = JsonDocument.Parse(line);
            var root = json.RootElement;
            var request = root.GetProperty("request");
            var url = request.GetProperty("url").GetString()?.Split('?')[0] ?? "";
            string? route = url switch
            {
                "/fortnite/api/cloudstorage/system" => "Hotfix list",
                _ when url.StartsWith("/fortnite/api/cloudstorage/system/") => "Hotfix file",
                _ when url.Contains("/versioncheck") => "Version check",
                _ when url.Contains("/matchmakingservice/ticket/") => "Match ticket",
                _ when url.Contains("/matchmaking/session/") => "Match session",
                _ => null
            };
            if (!root.GetProperty("response").GetProperty("status_code").TryGetInt32(out int code)
                || code is < 100 or > 599) return null;
            // Any other request the backend turned away, so a failure shows which route is missing.
            if (route == null)
                return code >= 400 ? $"Request {(url.Length > 120 ? url[..120] : url)} HTTP {code}" : null;
            var query = request.GetProperty("url").GetString()?.Split('?') is [_, var q] ? q : "";
            var bucket = route == "Match ticket" ? System.Web.HttpUtility.ParseQueryString(query)["bucketId"] : null;
            return bucket is { Length: > 0 and <= 120 } ? $"{route} HTTP {code} for {bucket}" : $"{route} HTTP {code}";
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException) { return null; }
    }

    private void Record(string text)
    {
        lock (output)
        {
            if (disposed) return;
            try { output.WriteLine($"{DateTime.Now:HH:mm:ss} {text}"); }
            catch (IOException) { }
        }
    }

    public void Dispose()
    {
        lock (output)
        {
            disposed = true;
            output.Dispose();
        }
    }
}
