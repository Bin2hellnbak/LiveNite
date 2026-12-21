using System.Security.Cryptography;
using System.Text.Json;

namespace LiveNite.Backend.PrivateServer;

public enum RuntimeComponent { LoginServer, LoginRedirect, GameServer, MemoryFix, LobbyFix, VisualCRuntime }

// Path is relative to the Data folder so the app can move. The hash is checked again before each use.
public sealed record ComponentFile(string Path, string Sha256);

public sealed record RuntimeSettings
{
    public Dictionary<RuntimeComponent, ComponentFile> Components { get; init; } = [];
    public bool HideQuestObjects { get; init; } = true;
    // Matches start without a storm, so the whole island stays open.
    public bool NoStorm { get; init; }
    // The event starts on a timer, this many minutes after the first player joins (or after starting, on 4.5).
    public bool EventTimer { get; init; }
    public double EventTimerMinutes { get; init; } = 5;
    public string PlayerName { get; init; } = "Player";
    // The player's own video for the big screen at Risky Reels. It stays where it is and is never shared.
    public string? EventFilm { get; init; }
    // Game settings by Fortnite property name. A missing key leaves the game's own value alone.
    public Dictionary<string, double> Game { get; init; } = [];
    // Key bindings by GameKey.Id, as "Key1" or "Key1,Key2".
    public Dictionary<string, string> Keys { get; init; } = [];
    // 2 once every game setting and key holds a value, starting from Fortnite's defaults.
    // Earlier releases copied values from the saves or left them empty.
    public int GameSettingsVersion { get; init; }
}

// The files a match runs on. Each release carries them, and Play checks them before starting.
public sealed class RuntimeComponentStore(string applicationDirectory, string? releaseManifest = null)
{
    private static readonly JsonSerializerOptions Format = new(JsonSerializerOptions.Web)
    {
        WriteIndented = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    // The older cobalt.dll redirect is deliberately absent. Windows security reports it as a trojan.
    private static readonly IReadOnlyDictionary<RuntimeComponent, string> Names =
        new Dictionary<RuntimeComponent, string>
        {
            [RuntimeComponent.LoginServer] = "BackendServer.exe",
            [RuntimeComponent.LoginRedirect] = "sinum.dll",
            [RuntimeComponent.GameServer] = "LiveNite.Server.dll",
            [RuntimeComponent.MemoryFix] = "memory.dll",
            [RuntimeComponent.LobbyFix] = "LiveNite.Client.dll",
            [RuntimeComponent.VisualCRuntime] = "vcruntime140_1.dll"
        };

    public string DataDirectory { get; } = Path.Combine(Path.GetFullPath(applicationDirectory), "Data");
    private string SettingsPath => Path.Combine(DataDirectory, "runtime.json");

    public RuntimeSettings Settings { get; private set; } = new();

    public void Load()
    {
        try
        {
            var saved = JsonSerializer.Deserialize<RuntimeSettings>(File.ReadAllText(SettingsPath), Format);
            Settings = saved is { Components: not null, PlayerName: not null } ? saved with { Game = saved.Game ?? [], Keys = saved.Keys ?? [] } : new();

        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            // Nothing here is irreplaceable.
            Settings = new();
        }
        // Start from Fortnite's defaults once, and give any setting added in a later release its default.
        var game = Settings.GameSettingsVersion < 2 ? GameSettings.DefaultValues() : new Dictionary<string, double>(Settings.Game);
        var keys = Settings.GameSettingsVersion < 2 ? GameSettings.DefaultKeys() : new Dictionary<string, string>(Settings.Keys);
        foreach (var (key, value) in GameSettings.DefaultValues()) game.TryAdd(key, value);
        foreach (var (key, value) in GameSettings.DefaultKeys()) keys.TryAdd(key, value);
        if (Settings.GameSettingsVersion == 2 && game.Count == Settings.Game.Count && keys.Count == Settings.Keys.Count) return;
        var filled = Settings with { Game = game, Keys = keys, GameSettingsVersion = 2 };
        try { Save(filled); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Settings = filled; }
    }

    public void SetHideQuestObjects(bool hide) => Save(Settings with { HideQuestObjects = hide });

    public void SetNoStorm(bool none) => Save(Settings with { NoStorm = none });

    public void SetEventTimer(bool on, double minutes) => Save(Settings with { EventTimer = on, EventTimerMinutes = Math.Clamp(minutes, 1, 240) });

    public void SetEventFilm(string? path) => Save(Settings with { EventFilm = path });

    public void SetPlayerName(string name) => Save(Settings with { PlayerName = name });

    public void SetGame(Dictionary<string, double> values) => Save(Settings with { Game = values });

    public void SetKeys(Dictionary<string, string> keys) => Save(Settings with { Keys = keys });

    public IReadOnlyList<RuntimeComponent> Missing(SessionMode mode)
    {
        // A player joining someone else's match signs in locally but does not host.
        RuntimeComponent[] required = mode == SessionMode.JoinMatch
            ? [RuntimeComponent.LoginServer, RuntimeComponent.LoginRedirect]
            : [RuntimeComponent.LoginServer, RuntimeComponent.LoginRedirect, RuntimeComponent.GameServer];
        return [.. required.Where(item => PathOf(item) is null)];
    }

    private static bool IsHeadlessServer(string path) => Path.GetFileName(path).Equals(
        FileNameOf(RuntimeComponent.GameServer), StringComparison.OrdinalIgnoreCase);

    public string? PathOf(RuntimeComponent component)
        => Settings.Components.TryGetValue(component, out var file)
            && (component != RuntimeComponent.GameServer || IsHeadlessServer(file.Path))
            && Path.GetFullPath(file.Path, DataDirectory) is var path && File.Exists(path) ? path : null;

    internal async Task VerifyAsync(SessionMode mode, CancellationToken token)
    {
        // Personal settings cannot authorize different binaries or change the expected hashes.
        if (releaseManifest != null)
        {
            try
            {
                var expected = JsonSerializer.Deserialize<RuntimeSettings>(File.ReadAllText(releaseManifest), Format)?.Components;
                if (expected == null || expected.Count != Names.Count || Settings.Components.Count != Names.Count ||
                    Names.Any(pair => !expected.TryGetValue(pair.Key, out var file) || file == null ||
                        file.Path != Path.Combine(pair.Key == RuntimeComponent.LoginServer ? @"Runtime\LoginServer" : "Runtime", pair.Value) ||
                        !Settings.Components.TryGetValue(pair.Key, out var local) || local != file))
                    throw new InvalidDataException();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                throw new BackendException(BackendFailure.IntegrityFailure, "Cannot verify the runtime against the installed release. Play stopped.");
            }
        }
        if (Missing(mode) is { Count: > 0 } missing)
        {
            throw new BackendException(BackendFailure.RuntimeUnavailable,
                $"LiveNite is missing its {string.Join(" and ", missing.Select(Label))}. Check Windows Security protection history before reinstalling.");
        }
        foreach (var (component, file) in Settings.Components)
        {
            if (PathOf(component) is { } path && await HashAsync(path, token).ConfigureAwait(false) != file.Sha256)
            {
                throw new BackendException(BackendFailure.IntegrityFailure,
                    $"LiveNite's copy of the {Label(component)} has changed. Play stopped. Check Windows Security protection history.");
            }
        }
    }

    public static string Label(RuntimeComponent component) => component switch
    {
        RuntimeComponent.LoginServer => "backend server",
        RuntimeComponent.LoginRedirect => "login redirect",
        RuntimeComponent.GameServer => "game server",
        RuntimeComponent.LobbyFix => "lobby fix",
        RuntimeComponent.VisualCRuntime => "Visual C++ runtime",
        _ => "memory fix"
    };

    public static string FileNameOf(RuntimeComponent component) => Names[component];

    private void Save(RuntimeSettings settings)
    {
        Directory.CreateDirectory(DataDirectory);
        var temporary = Path.Combine(DataDirectory, $"runtime-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(settings, Format));
            File.Move(temporary, SettingsPath, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
        Settings = settings;
    }

    private static async Task<string> HashAsync(string path, CancellationToken token)
    {
        try
        {
            await using var stream = File.OpenRead(path);
            return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false));
        }
        catch (IOException error) when (IsVirusBlock(error))
        {
            throw Blocked(path);
        }
    }

    private static bool IsVirusBlock(IOException error)
        => error.HResult is unchecked((int)0x800700E1) or unchecked((int)0x800700E2);

    private static BackendException Blocked(string path) => new(BackendFailure.IntegrityFailure,
        $"Windows security blocked {Path.GetFileName(path)} as malicious, so LiveNite will not use it.");
}
