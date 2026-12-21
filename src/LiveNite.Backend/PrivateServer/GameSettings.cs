using System.IO.Compression;
using System.Text;

namespace LiveNite.Backend.PrivateServer;

public enum GameSettingKind { Sensitivity, Percent, Toggle }

// One setting Fortnite keeps in its per-version settings file. Key is the game's own property name.
// A key binding LiveNite offers. Axis actions share a name and differ by scale.
// Default is the key Fortnite's standard keyboard layout uses (ConfigKBM_Athena in DefaultInput.ini, the same in 7.20 and 12.41).
public sealed record GameKey(string Action, float Scale, bool Axis, string Group, string Label, string Default)
{
    public string Id => Scale < 0 ? Action + "|-" : Action;
}

// Default is Fortnite's own value, in the file's units (fractions for percentages).
public sealed record GameSetting(string Key, string Group, string Label, GameSettingKind Kind, double Default, double Min = 0, double Max = 100);

// Settings set on the Profile page are copied into each version's settings file before a match.
// Values set inside the game last until LiveNite starts the next match; they never change the Profile page.
public static class GameSettings
{
    public static readonly GameSetting[] Catalog =
    [
        new("MouseSensitivityX", "Mouse", "Sensitivity X", GameSettingKind.Sensitivity, 0.07, 0.001, 1),
        new("MouseSensitivityY", "Mouse", "Sensitivity Y", GameSettingKind.Sensitivity, 0.07, 0.001, 1),
        new("TargetingSlow", "Mouse", "Aiming sensitivity (ADS)", GameSettingKind.Percent, 0.65, 1, 100),
        new("ScopedSlow", "Mouse", "Scope sensitivity", GameSettingKind.Percent, 0.65, 1, 100),
        new("bInvertedLook", "Mouse", "Invert view", GameSettingKind.Toggle, 0),
        new("bSprintByDefault", "Movement and combat", "Auto sprint", GameSettingKind.Toggle, 0),
        new("bToggleSprint", "Movement and combat", "Toggle sprint", GameSettingKind.Toggle, 0),
        new("bSprintCancelsReload", "Movement and combat", "Sprint cancels reload", GameSettingKind.Toggle, 1),
        new("bTargetingToggleable", "Movement and combat", "Toggle aiming", GameSettingKind.Toggle, 0),
        new("bTapInteractEnabled", "Movement and combat", "Tap to search and interact", GameSettingKind.Toggle, 0),
        new("bAutoOpenDoors", "Movement and combat", "Auto open doors", GameSettingKind.Toggle, 1),
        new("bAutoPickupWeapons", "Movement and combat", "Auto pick up weapons", GameSettingKind.Toggle, 1),
        new("bAutoSortConsumablesToRight", "Movement and combat", "Auto sort healing to the right", GameSettingKind.Toggle, 0),
        new("bAutoEquipBetterItems", "Movement and combat", "Auto equip better items", GameSettingKind.Toggle, 0),
        new("bUseHoldToSwapPickup", "Movement and combat", "Hold to swap pickup", GameSettingKind.Toggle, 0),
        new("bTurboBuild", "Building", "Turbo building", GameSettingKind.Toggle, 1),
        new("bAutoChangeMaterial", "Building", "Auto material change", GameSettingKind.Toggle, 1),
        new("bEditConfirmOnReleaseEnabled", "Building", "Confirm edit on release", GameSettingKind.Toggle, 0),
        new("MusicVolume", "Sound", "Music volume", GameSettingKind.Percent, 0.5),
        new("SoundFXVolume", "Sound", "Sound effects volume", GameSettingKind.Percent, 1),
        new("DialogVolume", "Sound", "Dialogue volume", GameSettingKind.Percent, 1),
        new("ChatVolume", "Sound", "Voice chat volume", GameSettingKind.Percent, 1),
        new("CinematicsVolume", "Sound", "Cinematics volume", GameSettingKind.Percent, 1),
        new("bEnableSubtitles", "Sound", "Subtitles", GameSettingKind.Toggle, 0),
        new("bVisualizeAudioSources", "Sound", "Visualize sound effects", GameSettingKind.Toggle, 0),
        new("HUDScale", "Screen", "HUD scale", GameSettingKind.Percent, 1, 50, 100),
        new("bShowDamageNumbers", "Screen", "Show damage numbers", GameSettingKind.Toggle, 1),
    ];

    public static readonly GameKey[] Keys =
    [
        new("MoveForward", 1, true, "Movement keys", "Move forward", "W,Up"),
        new("MoveForward", -1, true, "Movement keys", "Move back", "S,Down"),
        new("MoveRight", -1, true, "Movement keys", "Move left", "A,Left"),
        new("MoveRight", 1, true, "Movement keys", "Move right", "D,Right"),
        new("Jump", 1, false, "Movement keys", "Jump", "SpaceBar"),
        new("Sprint", 1, false, "Movement keys", "Sprint", "LeftShift"),
        new("Crouch", 1, false, "Movement keys", "Crouch", "LeftControl"),
        new("AutoRun", 1, false, "Movement keys", "Auto run", "Equals,NumLock"),
        new("Fire", 1, false, "Combat keys", "Fire", "LeftMouseButton"),
        new("Target", 1, false, "Combat keys", "Aim", "RightMouseButton"),
        new("Reload", 1, false, "Combat keys", "Reload", "R"),
        new("Use", 1, false, "Combat keys", "Use and search", "E"),
        new("HotbarKey1", 1, false, "Combat keys", "Harvesting tool", "F"),
        new("HotbarKey2", 1, false, "Combat keys", "Weapon slot 1", "One"),
        new("HotbarKey3", 1, false, "Combat keys", "Weapon slot 2", "Two"),
        new("HotbarKey4", 1, false, "Combat keys", "Weapon slot 3", "Three"),
        new("HotbarKey5", 1, false, "Combat keys", "Weapon slot 4", "Four"),
        new("HotbarKey6", 1, false, "Combat keys", "Weapon slot 5", "Five"),
        new("SwitchQuickbar", 1, false, "Combat keys", "Switch quickbar", "Q"),
        new("HotbarKeyF1", 1, false, "Building keys", "Wall", "Z,ThumbMouseButton2"),
        new("HotbarKeyF2", 1, false, "Building keys", "Floor", "X"),
        new("HotbarKeyF3", 1, false, "Building keys", "Stairs", "C,ThumbMouseButton"),
        new("HotbarKeyF4", 1, false, "Building keys", "Roof", "V"),
        new("HotbarKeyF5", 1, false, "Building keys", "Trap", "Y"),
        new("TrapPicker", 1, false, "Building keys", "Trap picker", "F3"),
        new("BuildConfirm", 1, false, "Building keys", "Place building", "LeftMouseButton"),
        new("RotatePrimitiveClockwise", 1, false, "Building keys", "Rotate building", "R"),
        new("ChangeMaterial", 1, false, "Building keys", "Change material", "RightMouseButton"),
        new("PerformBuildingImprovementInteraction", 1, false, "Building keys", "Repair or upgrade", "H"),
        new("PerformBuildingEditInteraction", 1, false, "Building keys", "Edit", "G"),
        new("EditSelect", 1, false, "Building keys", "Select edit", "LeftMouseButton"),
        new("BuildingEditReset", 1, false, "Building keys", "Reset edit", "RightMouseButton"),
        new("ToggleFullScreenMap", 1, false, "Other keys", "Map", "M"),
        new("ToggleInventory", 1, false, "Other keys", "Inventory", "Tab,I"),
        new("EmotePicker", 1, false, "Other keys", "Emote", "B"),
        new("Chat", 1, false, "Other keys", "Chat", "Enter"),
        new("PushToTalk", 1, false, "Other keys", "Push to talk", "T"),
        new("ToggleCursorMode", 1, false, "Other keys", "Show cursor", "LeftAlt,RightAlt"),
    ];

    public static Dictionary<string, double> DefaultValues() => Catalog.ToDictionary(setting => setting.Key, setting => setting.Default);

    public static Dictionary<string, string> DefaultKeys() => Keys.ToDictionary(key => key.Id, key => key.Default);

    private const string Volumes = "bAudioVolumesInitialized";

    public static string FileFor(string dataDirectory, int changelist) =>
        Path.Combine(dataDirectory, "Saved", "LawinServer", "ClientSettings", $"ClientSettings-{changelist}.Sav");

    public static Dictionary<string, double>? Read(string path)
    {
        try
        {
            var save = SaveFile.Load(File.ReadAllBytes(path));
            if (save is null) return null;
            var known = Catalog.Select(setting => setting.Key).ToHashSet();
            var values = new Dictionary<string, double>();
            foreach (var property in save.Properties.Where(p => known.Contains(p.Name)))
            {
                if (property.Type == "FloatProperty") values[property.Name] = BitConverter.ToSingle(save.Data, property.Value);
                else if (property.Type == "BoolProperty") values[property.Name] = save.Data[property.BoolAt] != 0 ? 1 : 0;
            }
            return values;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
    }

    // A save's header and closing bytes, which hold only version numbers. Used to build Templates.
    public static string? TemplateOf(string path)
    {
        var raw = File.ReadAllBytes(path);
        var save = SaveFile.Load(raw);
        if (save is null || save.Properties.Count == 0) return null;
        bool compressed = Encoding.ASCII.GetString(raw, 0, 4) == "ECFD";
        return $"new({BitConverter.ToInt32(save.Data, 14)}, \"{Convert.ToBase64String(save.Data[..save.Properties[0].Start])}\", " +
            $"\"{Convert.ToBase64String(save.Data[(save.NoneAt + 9)..])}\", {(compressed ? $"\"{Convert.ToBase64String(raw[4..12])}\"" : "null")}),";
    }

    private sealed record Template(int Changelist, string Header, string Closing, string? Compressed);

    // Headers from 4.5, 7.20, 10.40 and 12.41. A new file borrows the nearest one at or below its own build.
    private static readonly Template[] Templates =
    [
        new(4159770, "fiFX8AQCAAAEABQAAAAaeT8AFwAAACsrRm9ydG5pdGUrUmVsZWFzZS00LjUAEAAAAA==", "AAAAAA==", null),
        new(4727874, "fiFX8AUCAAAEABYAAABCJEgAGAAAACsrRm9ydG5pdGUrUmVsZWFzZS03LjIwABgAAAA=", "AAAAAA==", null),
        new(9380822, "fiFX8AUCAAAEABcAAADWI48AGQAAACsrRm9ydG5pdGUrUmVsZWFzZS0xMC40MAAjAAAA", "AAAAAA==", "GfYAAAEAAAA="),
        new(12905909, "oAkYjAYCAAAEABkAAAC17cQAGQAAACsrRm9ydG5pdGUrUmVsZWFzZS0xMi40MQAmAAAAAQM4AAAAe0clCQFAPXZz1pGdEbR1CwEAAAAbIYhCxhZIRbJndhoAKnpQAQAAAPp69fyDQnZQWOapuTItoP84AAAATnzngqVDIzPFE2u08w0xlwAAAAD7DIKnWUOnIBQsVIxQzyOWAgAAAO0KMRFhTVUuo5pnrywIocURAAAAtiykIG9KzoHpqMOYP+Ea0gEAAAApI6V2tUUjCUHYrpjYai/PAgAAAAdpvF+uQMhVhPFnjj/x/14BAAAAEuQm+01LFR8KVXKTcC8dlgMAAAD7QUn5XE+2Ge8VE4WBH/YLBQAAAGu8bKfuTGNR3hd+iJVDPUYRAAAAItVUnL5PJqhGByGU0IK0YRwAAADkMtiwDU+JH7d+z6yiSv02CgAAAChDxuFTTSyiho5so4y9F2QAAAAAPMFeN/tI5AbwhAC1fnEqJgQAAADtaLDk6UKU9AvaMaJBu0YuJQAAAD90/M+ARLBD3xSRk3MgHRckAAAAtUkrsOlEILu3MgSjYAPkUgIAAABcEOSktUmhWcRAxafu335UAAAAAMkxyDncR+ZaF5xEmnyOHD4AAAAAMxvweJhP6uvqhLS5olq5zAIAAAAPODFm4ENNLSfPCYBaqVZpAAAAAJ+L+BL8SnWIDNl8pim9OjgkAAAATOdaexBMcNKYV1ipWiohCwsAAAAYaSnX3UvWHahk4p2EOME8AgAAAHhSocL+Sue//5AXbFX3HVMBAAAA1KOsbsFM7EDti4a3xY9CCQMAAADddeUpJ0aj4HbSEJ3q3CwjEQAAAF2mQ69HSdN/jj5zmAW7wdkCAAAA7Gwma49Lxx7Z5AujB/xCCQEAAABhPfcN6kc/oumJJ7eaSUEMAQAAAIYYHWCET2Ss3tMWqtbH6g0fAAAA1rz/nVgBT0mCEiHiiKiSPAgAAACs0K7yb0H+mn+qZIb81ib6AQAAAAsfTxelRca06C4/sX2R+9AKAAAAg0r5NWxAWOL1CRijfCQQliUAAABuwY+24kIbi1whU7T+RIgFAQAAAAaF4bLCz3NCu/ROpQe6i3UBAAAAGU0MQ3BJVHFpm2mH5bCQ3w4AAAC9Mv6qFEyVUyVearbd0TIQAQAAAI7hryNYTuFMUsJhjbe+U7kLAAAA6rdipDpOmfQf7MGZsuEkggIAAAC9/bUuEE2sAY/zNoHapZMzBQAAAE81nVAvSeb2soVJpxxjPAcAAAAA555/cTpJsOkykbOIB4E4GwYAAABA61ZK3BH1EH4005LnasmyAgAAAABKiteXRljotRmourRGfUgRAAAAhvh5VR9MOpN7CLqDL7lhYwEAAABSvi9hC0BT2pFPDZF8hbGfAQAAADZ6I6TJQerK+Biij/MbaFgEAAAAdT9OgElLiHAGjNak3LZ+PAUAAADyCmj7o0vvWbUZqLo9RMhzAgAAAA63UJkXThq0DfrMu9Z/gVcBAAAAllGWq/wI2EWNIte3nlateAEAAAA5f+kYGeSNRotInE6W8MW5AQAAAA==", "AAAAAA==", "GfYAAAEAAAA=")
    ];

    // Fortnite writes its settings file only after a setting changes in the game. Make one so LiveNite's settings apply from the first start.
    public static bool Create(string path, string version, int changelist)
    {
        if (File.Exists(path)) return false;
        var template = Templates.Where(t => t.Changelist <= changelist).MaxBy(t => t.Changelist) ?? Templates.MinBy(t => t.Changelist)!;
        var header = Convert.FromBase64String(template.Header);
        int branchLength = BitConverter.ToInt32(header, 18);
        var output = new MemoryStream();
        output.Write(header, 0, 14);
        output.Write(BitConverter.GetBytes(changelist));
        var branch = "++Fortnite+Release-" + version;
        output.Write(BitConverter.GetBytes(branch.Length + 1));
        output.Write(Encoding.ASCII.GetBytes(branch));
        output.WriteByte(0);
        output.Write(header, 22 + branchLength, header.Length - 22 - branchLength);
        // The game marks the old single sensitivity as moved to X and Y this way.
        output.Write(BitConverter.GetBytes(17));
        output.Write(Encoding.ASCII.GetBytes("MouseSensitivity\0"));
        output.Write(BitConverter.GetBytes(14));
        output.Write(Encoding.ASCII.GetBytes("FloatProperty\0"));
        output.Write(BitConverter.GetBytes(4));
        output.Write(BitConverter.GetBytes(0));
        output.WriteByte(0);
        output.Write(BitConverter.GetBytes(-1f));
        output.Write(BitConverter.GetBytes(5));
        output.Write(Encoding.ASCII.GetBytes("None\0"));
        output.Write(Convert.FromBase64String(template.Closing));
        var data = output.ToArray();
        byte[] file = data;
        if (template.Compressed is not null)
        {
            var packed = new MemoryStream();
            packed.Write(Encoding.ASCII.GetBytes("ECFD"));
            packed.Write(Convert.FromBase64String(template.Compressed));
            packed.Write(BitConverter.GetBytes(data.Length));
            using (var deflate = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true)) deflate.Write(data);
            file = packed.ToArray();
        }
        if (SaveFile.Load(file) is null) return false;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, file);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    public static List<GameBinding> ReadBindings(string path)
    {
        try
        {
            var save = SaveFile.Load(File.ReadAllBytes(path));
            return save is null || save.Properties.Count == 0 ? [] : GameBindings.Read(save.Data, save.Properties[0].Start, save.NoneAt);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { return []; }
    }

    // Every setting and key LiveNite manages ends up either at the Profile value or removed, so the game uses its own default.
    // Returns false when the file is missing, unchanged, or in a form LiveNite does not recognise (then it is left alone).
    public static bool Apply(string path, IReadOnlyDictionary<string, double> values, IReadOnlyDictionary<string, string>? keys = null)
    {
        if (!File.Exists(path)) return false;
        byte[] original;
        try { original = File.ReadAllBytes(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
        var save = SaveFile.Load(original);
        if (save is null) return false;

        var data = (byte[])save.Data.Clone();
        var added = new MemoryStream();
        var removed = new HashSet<string>();
        void Set(string name, bool toggle, double value)
        {
            var found = save.Properties.FirstOrDefault(p => p.Name == name);
            if (found is null) SaveFile.WriteTag(added, name, toggle, value);
            else if (toggle && found.Type == "BoolProperty") data[found.BoolAt] = (byte)(value != 0 ? 1 : 0);
            else if (!toggle && found.Type == "FloatProperty") BitConverter.TryWriteBytes(data.AsSpan(found.Value, 4), (float)value);
        }
        foreach (var setting in Catalog)
        {
            if (!values.TryGetValue(setting.Key, out var value)) { removed.Add(setting.Key); continue; }
            bool toggle = setting.Kind == GameSettingKind.Toggle;
            Set(setting.Key, toggle, toggle ? value : Math.Clamp(value, ToFile(setting, setting.Min), ToFile(setting, setting.Max)));
        }
        // Without this flag the game replaces the volumes with its defaults.
        if (Catalog.Any(setting => setting.Key.EndsWith("Volume") && values.ContainsKey(setting.Key))) Set(Volumes, true, 1);

        var map = save.Properties.FirstOrDefault(p => p.Name == "UserBindingsPerSubGame" && p.Type == "MapProperty");
        var bound = Keys.Select(key => (key.Action, key.Scale, key.Axis, keys?.GetValueOrDefault(key.Id))).ToArray();
        byte[]? bindings = null;
        var managed = Keys.Select(key => (key.Action, Math.Sign(key.Scale))).ToHashSet();
        if (bound.Any(key => key.Item4 is not null)
            || (map is not null && GameBindings.Read(data, map.Start, map.End).Any(b => managed.Contains((b.Action, Math.Sign(b.Scale))))))
        {
            try { bindings = GameBindings.Rewrite(map is null ? null : GameBindings.FindMap(data, map.Start, map.End), bound); }
            catch (InvalidDataException) { return false; }
        }

        // Rebuild the body property by property, then add new settings before the closing "None".
        var body = new MemoryStream();
        body.Write(data, 0, save.Properties.Count > 0 ? save.Properties[0].Start : save.NoneAt);
        foreach (var property in save.Properties)
        {
            if (removed.Contains(property.Name)) continue;
            if (property == map && bindings is not null) body.Write(bindings);
            else body.Write(data, property.Start, property.End - property.Start);
        }
        body.Write(added.ToArray());
        if (bindings is not null && map is null) body.Write(bindings);
        body.Write(data, save.NoneAt, data.Length - save.NoneAt);

        var plain = body.ToArray();
        if (plain.AsSpan().SequenceEqual(save.Data)) return false;
        var result = save.Rebuild(plain);
        if (SaveFile.Load(result) is null) return false;
        try
        {
            var keep = path + ".original";
            if (!File.Exists(keep)) File.Copy(path, keep);
            var temporary = path + ".livenite.tmp";
            File.WriteAllBytes(temporary, result);
            File.Move(temporary, path, overwrite: true);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }
    // The page shows percentages and the file keeps fractions.
    public static double ToFile(GameSetting setting, double shown) =>
        setting.Kind == GameSettingKind.Percent ? shown / 100 : shown;

    public static double ToPage(GameSetting setting, double stored) =>
        setting.Kind == GameSettingKind.Percent ? Math.Round(stored * 100) : Math.Round(stored, 3);

    private sealed record Property(string Name, string Type, int Start, int Value, int End, int BoolAt);

    // Fortnite's settings file: a header, then tagged properties ending with "None". Newer builds zlib-compress it behind "ECFD".
    private sealed class SaveFile
    {
        public required byte[] Data { get; init; }
        public required List<Property> Properties { get; init; }
        private byte[]? Compressed { get; init; }
        public int NoneAt { get; init; }

        public static SaveFile? Load(byte[] raw)
        {
            try
            {
                byte[] data = raw;
                byte[]? compressed = null;
                if (raw.Length > 16 && Encoding.ASCII.GetString(raw, 0, 4) == "ECFD")
                {
                    using var inflate = new ZLibStream(new MemoryStream(raw, 16, raw.Length - 16), CompressionMode.Decompress);
                    var output = new MemoryStream();
                    inflate.CopyTo(output);
                    data = output.ToArray();
                    if (data.Length != BitConverter.ToInt32(raw, 12)) return null;
                    compressed = raw[..16];
                }
                for (int start = 0; start < Math.Min(data.Length, 4096); start++)
                {
                    if (!LooksLikeTag(data, start)) continue;
                    var properties = new List<Property>();
                    int at = start;
                    if (Walk(data, ref at, properties, out int none) && data.Length - at is >= 0 and <= 8)
                        return new SaveFile { Data = data, Properties = properties, Compressed = compressed, NoneAt = none };
                }
            }
            catch (Exception error) when (error is InvalidDataException or ArgumentException or IndexOutOfRangeException) { }
            return null;
        }

        public byte[] Rebuild(byte[] data)
        {
            if (Compressed is null) return data;
            var file = new MemoryStream();
            file.Write(Compressed, 0, 12);
            file.Write(BitConverter.GetBytes(data.Length));
            using (var deflate = new ZLibStream(file, CompressionLevel.Optimal, leaveOpen: true)) deflate.Write(data);
            return file.ToArray();
        }

        public static void WriteTag(Stream output, string name, bool toggle, double value)
        {
            WriteString(output, name);
            WriteString(output, toggle ? "BoolProperty" : "FloatProperty");
            output.Write(BitConverter.GetBytes(toggle ? 0 : 4));
            output.Write(BitConverter.GetBytes(0));
            if (toggle) output.WriteByte((byte)(value != 0 ? 1 : 0));
            output.WriteByte(0);
            if (!toggle) output.Write(BitConverter.GetBytes((float)value));
        }

        private static void WriteString(Stream output, string text)
        {
            output.Write(BitConverter.GetBytes(text.Length + 1));
            output.Write(Encoding.ASCII.GetBytes(text));
            output.WriteByte(0);
        }

        private static bool LooksLikeTag(byte[] data, int at)
        {
            if (!TryString(data, ref at, out var name) || name.Length < 2 || name == "None") return false;
            return TryString(data, ref at, out var type) && type.EndsWith("Property");
        }

        // Walks the top-level properties and stops after the closing "None".
        private static bool Walk(byte[] data, ref int at, List<Property> properties, out int none)
        {
            none = -1;
            while (at < data.Length)
            {
                int start = at;
                if (!TryString(data, ref at, out var name)) return false;
                if (name == "None") { none = start; return true; }
                if (!TryString(data, ref at, out var type) || at + 8 > data.Length) return false;
                int size = BitConverter.ToInt32(data, at);
                at += 8;
                int boolAt = -1;
                switch (type)
                {
                    case "StructProperty":
                        if (!TryString(data, ref at, out _)) return false;
                        at += 16;
                        break;
                    case "BoolProperty":
                        boolAt = at++;
                        break;
                    case "ByteProperty" or "EnumProperty" or "ArrayProperty" or "SetProperty":
                        if (!TryString(data, ref at, out _)) return false;
                        break;
                    case "MapProperty":
                        if (!TryString(data, ref at, out _) || !TryString(data, ref at, out _)) return false;
                        break;
                }
                if (at >= data.Length) return false;
                if (data[at++] != 0) at += 16;
                if (size < 0 || at + size > data.Length) return false;
                properties.Add(new Property(name, type, start, at, at + size, boolAt));
                at += size;
            }
            return false;
        }

        private static bool TryString(byte[] data, ref int at, out string text)
        {
            text = "";
            if (at + 4 > data.Length) return false;
            int length = BitConverter.ToInt32(data, at);
            if (length <= 0 || length > 256 || at + 4 + length > data.Length || data[at + 3 + length] != 0) return false;
            for (int i = at + 4; i < at + 3 + length; i++) if (data[i] is < 32 or > 126) return false;
            text = Encoding.ASCII.GetString(data, at + 4, length - 1);
            at += 4 + length;
            return true;
        }
    }
}
