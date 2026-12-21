using System.Globalization;
using System.Net.NetworkInformation;
using System.Text;

namespace LiveNite.Backend.PrivateServer;

// Starts from tools/LoginServer, which holds the source. It reads its settings once at startup, so each session gets a freshly written config.
internal static class LoginServer
{
    // Names the file with calendar times that change while the match runs (see timeline.js): when the Cube
    // falls on 5.41, which LiveNite writes when the host presses Start, and The Device's clock on 12.61,
    // which the game server writes when its timer starts.
    public const string CalendarVariable = "LIVENITE_CALENDAR";

    public static void Prepare(string executable, string gameServerAddress, int gameServerPort, DateTimeOffset? eventTime, bool hideQuestObjects = true, bool cubeLake = false, string? lobbyPlaylist = null)
    {
        var folder = Path.GetDirectoryName(executable)!;
        // The server saves the locker here while it runs.
        Directory.CreateDirectory(Path.Combine(folder, "profiles"));
        var config = Path.Combine(folder, "Config", "config.ini");
        File.WriteAllText(config, Configure(File.ReadAllText(config), gameServerAddress, gameServerPort, eventTime, hideQuestObjects, cubeLake, lobbyPlaylist));
    }

    // cubeLake: on 5.41 the time is the Cube's fall into Loot Lake rather than the rocket launch.
    // lobbyPlaylist: the game server's playlist, which the lobby lists and selects. Empty leaves the lobby as it is.
    internal static string Configure(string template, string address, int port, DateTimeOffset? eventTime, bool hideQuestObjects = true, bool cubeLake = false, string? lobbyPlaylist = null)
    {
        var rocket = cubeLake ? null : eventTime;
        var values = new Dictionary<string, string>
        {
            ["ip"] = address,
            ["port"] = port.ToString(CultureInfo.InvariantCulture),
            ["playlist"] = lobbyPlaylist ?? "",
            ["bEnableGeodeEvent"] = rocket is null ? "false" : "true",
            ["bEnableCrackInTheSky"] = rocket is null ? "false" : "true",
            // The server rebuilds the seasonal quest list at login.
            ["bCompletedSeasonalQuests"] = hideQuestObjects ? "true" : "false"
        };
        // The game server and every player read the Cube's moves from this calendar. Without a timer the
        // Cube waits by Loot Lake until the host presses Start, which moves the time (see CalendarVariable).
        if (cubeLake)
        {
            values["bEnableCubeLake"] = "true";
            values["cubeLakeDate"] = (eventTime?.UtcDateTime ?? new DateTime(9999, 1, 1, 0, 0, 0, DateTimeKind.Utc))
                .ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
        }
        if (rocket is { } time)
        {
            values["geodeEventStartDate"] = time.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
        }

        var result = new StringBuilder();
        foreach (var line in template.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n'))
        {
            var separator = line.IndexOf('=');
            var key = separator < 0 || line.StartsWith('#') ? null : line[..separator].Trim();
            result.Append(key is not null && values.Remove(key, out var value) ? $"{key}={value}" : line).Append('\n');
        }
        // Updates keep each player's own config.ini, so one from an older release can lack settings added since.
        foreach (var (key, section) in AddedLater)
            if (values.Remove(key, out var value)) result.Append($"[{section}]\n{key}={value}\n");
        if (values.Count > 0)
        {
            throw new BackendException(BackendFailure.RuntimeUnavailable,
                $"This login server does not support: {string.Join(", ", values.Keys)}.");
        }
        return result.ToString();
    }

    private static readonly (string Key, string Section)[] AddedLater = [("playlist", "Lobby")];

    public static bool TcpPortOpen(int port) => IPGlobalProperties.GetIPGlobalProperties()
        .GetActiveTcpListeners().Any(endpoint => endpoint.Port == port);

    public static bool UdpPortOpen(int port) => IPGlobalProperties.GetIPGlobalProperties()
        .GetActiveUdpListeners().Any(endpoint => endpoint.Port == port);
}
