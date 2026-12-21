using System.Text.Json;
using System.Text.Json.Nodes;

namespace LiveNite.Core;

// Installed releases can be replaced in their entirety. Keep mutable files
// outside the install and never bring executables over from an old ZIP.
public sealed class UserData(string home)
{
    public string Data => Path.Combine(home, "Data");
    private string Settings => Path.Combine(Data, "runtime.json");
    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };
    private static JsonObject Read(string path) => JsonNode.Parse(File.ReadAllText(path))?.AsObject()
        ?? throw new InvalidDataException("Cannot read LiveNite settings.");

    private static void Save(string file, string value)
    {
        var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, value);
            File.Move(temp, file, true);
        }
        finally { File.Delete(temp); }
    }

    public void Prepare(string defaults, string version)
    {
        Directory.CreateDirectory(Data);
        var marker = Path.Combine(Data, "installed-version.txt");
        // A missing executable may have been quarantined. Never restore it on restart.
        if (File.Exists(marker) && File.ReadAllText(marker) == version) return;
        // Someone updating has not seen what changed since their old version. A new player has nothing to catch up on.
        if (ChangesSeen == null) ChangesSeen = File.Exists(marker) ? File.ReadAllText(marker) : version;
        Install(defaults);
        Save(marker, version);
    }

    // The version whose changes the player last saw. It survives skipped updates and closing the app early.
    private string Seen => Path.Combine(Data, "changes-seen.txt");
    public string? ChangesSeen
    {
        get => File.Exists(Seen) ? File.ReadAllText(Seen) : null;
        set => Save(Seen, value!);
    }

    private void Install(string defaults)
    {
        var bundle = Read(Path.Combine(defaults, "runtime.json"));
        var settings = File.Exists(Settings) ? Read(Settings) : new JsonObject();
        // Update the executable paths and checksums together. Preserve personal preferences.
        settings["components"] = bundle["components"]!.DeepClone();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(defaults, "Runtime"), "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(defaults, file);
            var target = Path.Combine(Data, relative);
            var key = relative.Replace('\\','/');
            if (File.Exists(target) && (key.StartsWith("Runtime/LoginServer/profiles/", StringComparison.OrdinalIgnoreCase)
                || key.StartsWith("Runtime/LoginServer/Config/", StringComparison.OrdinalIgnoreCase))) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, true);
        }
        Save(Settings, settings.ToJsonString(Pretty));
        // Releases up to 1.0.4 had another name for the login server. Up to 1.0.74 kept copies of files that are now only inside it.
        var server = Path.Combine(Data, "Runtime", "LoginServer");
        try
        {
            File.Delete(Path.Combine(server, "lawinserver.exe"));
            foreach (var old in new[] { "responses", "public" })
                if (Directory.Exists(Path.Combine(server, old))) Directory.Delete(Path.Combine(server, old), recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    public void Import(string folder)
    {
        var source = File.Exists(Path.Combine(folder, "runtime.json")) ? folder : Path.Combine(folder, "Data");
        if (!File.Exists(Path.Combine(source, "runtime.json")) ||
            Path.GetFullPath(source).TrimEnd(Path.DirectorySeparatorChar).Equals(Path.GetFullPath(Data), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Choose the previous LiveNite folder containing Data and LiveNite.exe.");

        var old = Read(Path.Combine(source, "runtime.json"));
        var settings = Read(Settings);
        foreach (var key in new[] { "playerName", "hideQuestObjects" })
            if (old[key] != null) settings[key] = old[key]!.DeepClone();

        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
        var files = new List<string>();
        foreach (var name in new[] { "library.json", "build-folder.json", "locker.json" })
            if (File.Exists(Path.Combine(source, name))) files.Add(name);
        foreach (var sub in new[] { "Catalogs", "Verification", "Saved", "Runtime/LoginServer/profiles" })
        {
            var dir = Path.Combine(source, sub);
            if (!Directory.Exists(dir) || File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint)) continue;
            foreach (var file in Directory.EnumerateFiles(dir, "*", options))
            {
                if (Path.GetExtension(file).ToLowerInvariant() is ".json" or ".sav" or ".cache" or ".txt")
                    files.Add(Path.GetRelativePath(source, file));
            }
        }
        foreach (var name in files)
        {
            var file = Path.Combine(source, name);
            if (Path.GetExtension(name).Equals(".json", StringComparison.OrdinalIgnoreCase))
                using (JsonDocument.Parse(File.ReadAllBytes(file))) { }
        }
        foreach (var name in files)
        {
            var target = Path.Combine(Data, name);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(Path.Combine(source, name), target, true);
        }
        Save(Settings, settings.ToJsonString(Pretty));
    }
}