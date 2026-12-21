using System.Security.Cryptography;
using System.Text;

namespace LiveNite.Backend.Fortnite45;

// Only the cooked, tagged UE package layout verified on CL 4159770.
// The index is never opened. Neither encrypted nor compressed entries are supported.
internal sealed class CookedPackage
{
    internal sealed record Export(string Class, string Name, int Offset, int Size);
    internal sealed record Field(string Name, string Type, string Tag, int Offset, int Size);

    private readonly string[] names;
    private readonly string[] imports;
    private readonly byte[] payload;
    internal IReadOnlyList<Export> Exports { get; }

    internal CookedPackage(FileStream pak, long headerAt, long payloadAt, string headerHash, string payloadHash)
    {
        byte[] header = ReadEntry(pak, headerAt, headerHash);
        payload = ReadEntry(pak, payloadAt, payloadHash);
        int Read(int offset) => BitConverter.ToInt32(header, offset);
        Require(BitConverter.ToUInt32(header) == 0x9e2a83c1 && Read(4) == -7 && Read(24) == header.Length);
        Require(BitConverter.ToUInt32(payload, payload.Length - 4) == 0x9e2a83c1);

        names = new string[Read(41)];
        int cursor = Read(45);
        for (int i = 0; i < names.Length; i++)
        {
            int length = Read(cursor);
            Require(length > 0 && header[cursor + 3 + length] == 0);
            names[i] = Encoding.UTF8.GetString(header, cursor + 4, length - 1);
            cursor += length + 8; // FString size and two name hashes
        }

        imports = new string[Read(65)];
        for (int i = 0; i < imports.Length; i++)
        {
            int row = Read(69) + i * 28;
            imports[i] = names[Read(row + 20)];
        }

        int table = Read(61);
        var exports = new Export[Read(57)];
        Require(table + 104 * exports.Length == Read(73));
        string ExportName(int i) => names[Read(table + i * 104 + 16)];
        for (int i = 0; i < exports.Length; i++)
        {
            int row = table + i * 104;
            int type = Read(row);
            string kind = type < 0 ? imports[~type] : type > 0 ? ExportName(type - 1) : "Class";
            int size = checked((int)BitConverter.ToInt64(header, row + 28));
            int offset = checked((int)(BitConverter.ToInt64(header, row + 36) - header.Length));
            Require(size >= 0 && offset >= 0 && size <= payload.Length - offset);
            exports[i] = new(kind, ExportName(i), offset, size);
        }
        Exports = exports;
    }

    private static byte[] ReadEntry(FileStream pak, long offset, string expected)
    {
        Span<byte> header = stackalloc byte[53];
        pak.Position = offset;
        pak.ReadExactly(header);
        long size = BitConverter.ToInt64(header[8..]);
        Require(BitConverter.ToInt64(header) == 0 && size is > 0 and <= 8_000_000
            && BitConverter.ToInt64(header[16..]) == size && BitConverter.ToInt32(header[24..]) == 0
            && header[48] == 0);
        byte[] bytes = new byte[(int)size];
        pak.ReadExactly(bytes);
        // Pin the exact bytes before using any offsets or counts from the package.
        Require(Convert.ToHexString(SHA256.HashData(bytes)) == expected);
        return bytes;
    }

    internal static void Require(bool valid)
    {
        if (!valid) throw new InvalidDataException("Unexpected CL 4159770 event package or property layout.");
    }

    internal int Int(int at) => BitConverter.ToInt32(payload, at);
    internal long Long(int at) => BitConverter.ToInt64(payload, at);
    internal string Name(int at) => names[Int(at)];
    internal bool Contains(string literal) => payload.AsSpan().IndexOf(Encoding.ASCII.GetBytes(literal + "\0")) >= 0;
    internal string ObjectName(Field field)
    {
        int index = Int(field.Offset);
        Require(field.Type == "ObjectProperty" && index != 0);
        return index < 0 ? imports[~index] : Exports[index - 1].Name;
    }

    internal string AlwaysLoaded(string world) =>
        Exports.Where(x => x.Class == "LevelStreamingAlwaysLoaded")
            .Select(x => Name(Property(x, "WorldAsset").Offset))
            .Single(x => x.EndsWith("." + world, StringComparison.Ordinal));

    private Export Local(int offset)
    {
        int index = Int(offset);
        Require(index > 0 && index <= Exports.Count);
        return Exports[index - 1];
    }

    internal Export LocalObject(Export owner, string property)
    {
        var field = Property(owner, property);
        Require(field.Type == "ObjectProperty" && field.Size == 4);
        return Local(field.Offset);
    }

    internal Export Single(string kind) => Exports.Single(x => x.Class == kind);
    internal Field Property(Export item, string name) => Fields(item.Offset, item.Size).Single(x => x.Name == name);
    internal Field Property(Field item, string name) => Fields(item.Offset, item.Size).Single(x => x.Name == name);

    private IEnumerable<Field> Fields(int at, int length)
    {
        int end = checked(at + length);
        while (at + 8 <= end)
        {
            string name = Name(at);
            if (name == "None") yield break;
            string type = Name(at + 8);
            int size = Int(at + 16);
            at += 24;
            int extra = type switch
            {
                "StructProperty" => 24,
                "BoolProperty" => 1,
                "ByteProperty" or "EnumProperty" or "ArrayProperty" or "SetProperty" => 8,
                "MapProperty" => 16,
                _ => 0
            };
            string tag = extra >= 8 ? Name(at) : "";
            at += extra;
            if (payload[at++] != 0) at += 16;
            Require(size >= 0 && size <= end - at);
            yield return new(name, type, tag, at, size);
            at += size;
        }
    }

    internal (int Count, int Data) StructArray(Field field, string kind)
    {
        int count = Int(field.Offset);
        int elementTag = field.Offset + 4;
        Require(field.Type == "ArrayProperty" && field.Tag == "StructProperty"
            && Name(elementTag + 24) == kind && field.Size == Int(elementTag + 16) + 53);
        return (count, elementTag + 49);
    }

    internal GeodeRange Range(Field field)
    {
        int start = field.Offset;
        Require(field.Tag == "MovieSceneFrameRange" && field.Size == 10
            && payload[start] <= 1 && payload[start + 5] <= 1);
        return new(Int(start + 1), payload[start] == 1, Int(start + 6), payload[start + 5] == 1);
    }
}

