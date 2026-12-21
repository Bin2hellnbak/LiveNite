using System.Text;

namespace LiveNite.Backend.PrivateServer;

// One key binding as Fortnite stores it. Movement axes share a name and differ by scale (W is MoveForward +1, S is MoveForward -1).
public sealed record GameBinding(string Action, float Scale, string Key1, string Key2);

// Battle Royale key bindings inside the settings file:
// UserBindingsPerSubGame (map) -> ESubGame::Athena (struct) -> UserActionBindings (array of FortActionKeyMapping).
internal static class GameBindings
{
    private const string MapName = "UserBindingsPerSubGame";
    private const string Athena = "ESubGame::Athena";
    private const string ArrayName = "UserActionBindings";

    public sealed class Tag
    {
        public required string Name { get; init; }
        public required string Type { get; init; }
        public int Index { get; init; }
        // Everything between the array index and the value: type details, bool value and the GUID flag.
        public required byte[] Header { get; set; }
        public required byte[] Value { get; set; }
    }

    public static List<GameBinding> Read(byte[] data, int start, int end)
    {
        var map = FindMap(data, start, end);
        if (map is null) return [];
        var (_, entries) = ReadMap(map.Value);
        var athena = entries.FirstOrDefault(entry => entry.Key == Athena).Tags;
        var array = athena?.FirstOrDefault(tag => tag.Name == ArrayName);
        if (array is null) return [];
        var (_, elements) = ReadArray(array.Value);
        return elements.Select(Describe).OfType<GameBinding>().ToList();
    }

    // Returns the new bytes for the whole top-level map property, or null when the file layout is not one LiveNite knows.
    public static byte[] Rewrite(Tag? map, IEnumerable<(string Action, float Scale, bool Axis, string? Key)> keys)
    {
        map ??= new Tag
        {
            Name = MapName, Type = "MapProperty",
            Header = [.. Str("EnumProperty"), .. Str("StructProperty"), 0],
            Value = [0, 0, 0, 0, 0, 0, 0, 0]
        };
        var (removed, entries) = ReadMap(map.Value);
        int index = entries.FindIndex(entry => entry.Key == Athena);
        if (index < 0)
        {
            entries.Add((Athena, []));
            index = entries.Count - 1;
        }
        var athena = entries[index].Tags;
        var array = athena.FirstOrDefault(tag => tag.Name == ArrayName);
        if (array is null)
        {
            array = new Tag { Name = ArrayName, Type = "ArrayProperty", Header = [.. Str("StructProperty"), 0], Value = [] };
            athena.Insert(0, array);
        }
        var (inner, elements) = array.Value.Length == 0
            ? (new Tag { Name = ArrayName, Type = "StructProperty", Header = [.. Str("FortActionKeyMapping"), .. new byte[16], 0], Value = [] }, [])
            : ReadArray(array.Value);

        // All at default: an empty list is what a never-changed save holds, and the game then uses every default.
        var wanted = keys.ToArray();
        if (wanted.All(key => key.Key is null)) elements.Clear();
        foreach (var (action, scale, axis, key) in wanted)
        {
            bool Same(List<Tag> tags) => Describe(tags) is { } found && found.Action == action && Math.Sign(found.Scale) == Math.Sign(scale);
            // Default: drop the saved binding so the game uses its own.
            if (key is null)
            {
                elements.RemoveAll(Same);
                continue;
            }
            var element = elements.FirstOrDefault(Same);
            if (element is null)
            {
                element = [Name("ActionName", action)];
                if (axis) element.Add(Float("InputScale", scale));
                if (axis) element.Add(Bool("bIsAxisMapping", true));
                elements.Add(element);
            }
            var parts = key.Split(',');
            for (int slot = 0; slot < Math.Min(2, parts.Length); slot++)
            {
                var name = slot == 0 ? "KeyBind1" : "KeyBind2";
                var bind = KeyStruct(name, parts[slot]);
                int at = element.FindIndex(tag => tag.Name == name);
                if (at >= 0) element[at] = bind;
                else element.Insert(Math.Min(slot + 1, element.Count), bind);
            }
        }

        array.Value = WriteArray(inner, elements);
        entries[index] = (Athena, athena);
        map.Value = WriteMap(removed, entries);
        var output = new MemoryStream();
        WriteTag(output, map);
        return output.ToArray();
    }

    public static Tag? FindMap(byte[] data, int start, int end)
    {
        int at = start;
        while (at < end)
        {
            var tag = ReadTag(data, ref at);
            if (tag is null) return null;
            if (tag.Name == MapName && tag.Type == "MapProperty") return tag;
        }
        return null;
    }

    private static GameBinding? Describe(List<Tag> tags)
    {
        var action = tags.FirstOrDefault(tag => tag.Name == "ActionName");
        if (action is null) return null;
        var scale = tags.FirstOrDefault(tag => tag.Name == "InputScale");
        return new GameBinding(ReadStr(action.Value), scale is null ? 1 : BitConverter.ToSingle(scale.Value), KeyOf(tags, "KeyBind1"), KeyOf(tags, "KeyBind2"));
    }

    private static string KeyOf(List<Tag> tags, string name)
    {
        var bind = tags.FirstOrDefault(tag => tag.Name == name);
        if (bind is null) return "";
        int at = 0;
        var inner = ReadTags(bind.Value, ref at);
        var key = inner?.FirstOrDefault(tag => tag.Name == "KeyName");
        return key is null ? "" : ReadStr(key.Value) is var text && text != "None" ? text : "";
    }

    private static (int Removed, List<(string Key, List<Tag> Tags)> Entries) ReadMap(byte[] value)
    {
        int removed = BitConverter.ToInt32(value, 0);
        int count = BitConverter.ToInt32(value, 4);
        int at = 8;
        var entries = new List<(string, List<Tag>)>();
        for (int i = 0; i < count; i++)
        {
            var key = ReadStrAt(value, ref at) ?? throw new InvalidDataException("Bad binding map key.");
            var tags = ReadTags(value, ref at) ?? throw new InvalidDataException("Bad binding map value.");
            entries.Add((key, tags));
        }
        if (at != value.Length) throw new InvalidDataException("Binding map has trailing data.");
        return (removed, entries);
    }

    private static byte[] WriteMap(int removed, List<(string Key, List<Tag> Tags)> entries)
    {
        var output = new MemoryStream();
        output.Write(BitConverter.GetBytes(removed));
        output.Write(BitConverter.GetBytes(entries.Count));
        foreach (var (key, tags) in entries)
        {
            output.Write(Str(key));
            WriteTags(output, tags);
        }
        return output.ToArray();
    }

    private static (Tag Inner, List<List<Tag>> Elements) ReadArray(byte[] value)
    {
        int count = BitConverter.ToInt32(value, 0);
        int at = 4;
        var inner = ReadTag(value, ref at, skipValue: true) ?? throw new InvalidDataException("Bad binding array.");
        var elements = new List<List<Tag>>();
        for (int i = 0; i < count; i++)
            elements.Add(ReadTags(value, ref at) ?? throw new InvalidDataException("Bad binding."));
        if (at != value.Length) throw new InvalidDataException("Binding array has trailing data.");
        return (inner, elements);
    }

    private static byte[] WriteArray(Tag inner, List<List<Tag>> elements)
    {
        var body = new MemoryStream();
        foreach (var element in elements) WriteTags(body, element);
        inner.Value = body.ToArray();
        var output = new MemoryStream();
        output.Write(BitConverter.GetBytes(elements.Count));
        WriteTag(output, inner);
        return output.ToArray();
    }

    private static List<Tag>? ReadTags(byte[] data, ref int at)
    {
        var tags = new List<Tag>();
        while (true)
        {
            int start = at;
            var name = ReadStrAt(data, ref at);
            if (name is null) return null;
            if (name == "None") return tags;
            at = start;
            var tag = ReadTag(data, ref at);
            if (tag is null) return null;
            tags.Add(tag);
        }
    }

    // An array's inner tag carries the size of all elements but not the elements themselves.
    private static Tag? ReadTag(byte[] data, ref int at, bool skipValue = false)
    {
        var name = ReadStrAt(data, ref at);
        var type = name is null ? null : ReadStrAt(data, ref at);
        if (type is null || at + 8 > data.Length) return null;
        int size = BitConverter.ToInt32(data, at);
        int index = BitConverter.ToInt32(data, at + 4);
        at += 8;
        int header = at;
        switch (type)
        {
            case "StructProperty":
                if (ReadStrAt(data, ref at) is null) return null;
                at += 16;
                break;
            case "BoolProperty":
                at++;
                break;
            case "ByteProperty" or "EnumProperty" or "ArrayProperty" or "SetProperty":
                if (ReadStrAt(data, ref at) is null) return null;
                break;
            case "MapProperty":
                if (ReadStrAt(data, ref at) is null || ReadStrAt(data, ref at) is null) return null;
                break;
        }
        if (at >= data.Length) return null;
        if (data[at++] != 0) at += 16;
        var head = data[header..at];
        if (skipValue) return new Tag { Name = name!, Type = type, Index = index, Header = head, Value = [] };
        if (size < 0 || at + size > data.Length) return null;
        var value = data[at..(at + size)];
        at += size;
        return new Tag { Name = name!, Type = type, Index = index, Header = head, Value = value };
    }

    public static void WriteTag(Stream output, Tag tag)
    {
        output.Write(Str(tag.Name));
        output.Write(Str(tag.Type));
        output.Write(BitConverter.GetBytes(tag.Value.Length));
        output.Write(BitConverter.GetBytes(tag.Index));
        output.Write(tag.Header);
        output.Write(tag.Value);
    }

    private static void WriteTags(Stream output, List<Tag> tags)
    {
        foreach (var tag in tags) WriteTag(output, tag);
        output.Write(Str("None"));
    }

    private static Tag Name(string name, string value) =>
        new() { Name = name, Type = "NameProperty", Header = [0], Value = Str(value) };

    private static Tag Float(string name, float value) =>
        new() { Name = name, Type = "FloatProperty", Header = [0], Value = BitConverter.GetBytes(value) };

    private static Tag Bool(string name, bool value) =>
        new() { Name = name, Type = "BoolProperty", Header = [(byte)(value ? 1 : 0), 0], Value = [] };

    private static Tag KeyStruct(string name, string key)
    {
        var body = new MemoryStream();
        WriteTags(body, [Name("KeyName", key)]);
        return new() { Name = name, Type = "StructProperty", Header = [.. Str("Key"), .. new byte[16], 0], Value = body.ToArray() };
    }

    private static byte[] Str(string text) => [.. BitConverter.GetBytes(text.Length + 1), .. Encoding.ASCII.GetBytes(text), 0];

    private static string ReadStr(byte[] value)
    {
        int at = 0;
        return ReadStrAt(value, ref at) ?? "";
    }

    private static string? ReadStrAt(byte[] data, ref int at)
    {
        if (at + 4 > data.Length) return null;
        int length = BitConverter.ToInt32(data, at);
        if (length <= 0 || length > 1024 || at + 4 + length > data.Length || data[at + 3 + length] != 0) return null;
        var text = Encoding.ASCII.GetString(data, at + 4, length - 1);
        at += 4 + length;
        return text;
    }
}
