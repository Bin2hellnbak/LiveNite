using System.Diagnostics;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LiveNite.Core;

// Checksums of every build except 4.5, recorded on this PC. Only an explicit library import may
// record them. Inspect, verify and start never update them. 4.5 is checked against a list that ships with the app.
public sealed class RecordedCatalog(string applicationDirectory)
{
    public static readonly BuildIdentity SeasonX = new("10.40", 9380822);
    public const string Client = "FortniteGame/Binaries/Win64/FortniteClient-Win64-Shipping.exe";
    private const string Paks = "FortniteGame/Content/Paks/";
    internal string Manifest(string root, bool legacy = false)
    {
        var key = SHA256.HashData(Encoding.UTF8.GetBytes(root.ToUpperInvariant()));
        return Path.Combine(applicationDirectory, "Data", "Catalogs", $"{(legacy ? "legacy" : "10.40")}-{Convert.ToHexStringLower(key)}.json");
    }

    private static bool MatchesClient(FileStream stream, string path) => MatchesClient(stream, path, out _, default);

    internal static bool MatchesClient(FileStream stream, string path, out string? version, CancellationToken token)
    {
        version = null;
        stream.Position = 0;
        using var pe = new PEReader(stream, PEStreamOptions.LeaveOpen);
        if (pe.PEHeaders.CoffHeader.Machine != Machine.Amd64 || pe.PEHeaders.IsDll) return false;
        var info = FileVersionInfo.GetVersionInfo(path);
        var meta = $"{info.FileVersion} {info.ProductVersion}";
        const string tag = "++Fortnite+Release-10.40";
        const string cl = "9380822";
        bool release = meta.Contains(tag, StringComparison.Ordinal);
        bool changelist = meta.Contains(cl, StringComparison.Ordinal) ||
            (info.FileBuildPart << 16 | info.FilePrivatePart) == SeasonX.Changelist ||
            (info.ProductBuildPart << 16 | info.ProductPrivatePart) == SeasonX.Changelist;
        var wideTag = Encoding.Unicode.GetBytes(tag);
        var wideCl = Encoding.Unicode.GetBytes(cl);
        var widePrefix = Encoding.Unicode.GetBytes("++Fortnite+Release-");
        stream.Position = 0;
        var block = new byte[1024 * 1024];
        int carry = 0, bytes;
        while ((!release || !changelist) && (bytes = stream.Read(block, carry, block.Length - carry)) > 0)
        {
            token.ThrowIfCancellationRequested();
            var span = block.AsSpan(0, carry + bytes);
            if (version == null)
            {
                var pos = span.IndexOf("++Fortnite+Release-"u8);
                var wide = pos < 0;
                if (wide) pos = span.IndexOf(widePrefix);
                if (pos >= 0 && (span.Length - pos >= 72 || stream.Position == stream.Length))
                {
                    var data = span.Slice(pos, Math.Min(span.Length - pos, 72));
                    version = BuildDiscovery.Identify((wide ? Encoding.Unicode : Encoding.ASCII).GetString(data), "");
                }
            }
            release |= span.IndexOf("++Fortnite+Release-10.40"u8) >= 0 || span.IndexOf(wideTag) >= 0;
            changelist |= span.IndexOf("9380822"u8) >= 0 || span.IndexOf(wideCl) >= 0;
            carry = Math.Min(72, span.Length);
            span[^carry..].CopyTo(block);
        }
        return release && changelist;
    }

    // This exact 64 KiB block was rejected by both the 10.40 server and client.
    // A local SHA-256 baseline alone could otherwise bless the damaged first copy.
    // Only flag the observed bad payload, never edit game data or infer that other
    // payloads are good. The game still performs its normal signature checks.
    private static void CheckKnownDamagedArchive(string folder)
    {
        const string name = "pakchunk10_s6-WindowsClient.pak";
        const int block = 164, size = 65536;
        var path = Path.Combine(folder, name);
        if (!File.Exists(path)) return;
        using var stream = File.OpenRead(path);
        // The game's diagnostic prints the last zero-based block index (65683).
        if ((stream.Length + size - 1) / size != 65684) return;
        stream.Position = (long)block * size;
        var buffer = new byte[size];
        stream.ReadExactly(buffer);
        uint crc = uint.MaxValue;
        foreach (var value in buffer)
        {
            crc ^= value;
            for (int i = 0; i < 8; i++)
                crc = (crc & 1) == 0 ? crc >> 1 : (crc >> 1) ^ 0xEDB88320u;
        }
        if (~crc == 0xA6A58736u)
            throw new InvalidDataException($"Fortnite rejected block 164 of {name}. Restore this file and the matching .sig from a clean 10.40 CL 9380822 copy, then import the repaired build in a fresh folder.");
    }

    internal static string[] Inventory(string root, bool legacy = false)
    {
        var folder = Path.Combine(root, Paks);
        if (!Directory.Exists(Path.Combine(root, "Engine")) || !Directory.Exists(folder))
            throw new InvalidDataException("Select the complete build folder containing Engine and FortniteGame.");
        if (!legacy) CheckKnownDamagedArchive(folder);
        var archives = Directory.EnumerateFiles(folder, "*", SearchOption.TopDirectoryOnly)
            .Where(path => Path.GetExtension(path).ToLowerInvariant() is ".pak" or ".sig" or ".utoc" or ".ucas")
            .Select(path => Paks + Path.GetFileName(path)).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        if (legacy)
        {
            if (!archives.Any(p => p.EndsWith(".pak", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("No game archives found.");
            return [Client, .. archives];
        }
        foreach (var chunk in new[] { "pakchunk0-WindowsClient.pak", "pakchunk1-WindowsClient.pak" })
            if (!archives.Contains(Paks + chunk, StringComparer.OrdinalIgnoreCase))
                throw new InvalidDataException($"Missing 10.40 archive {chunk}.");
        return [Client, .. archives];
    }

    internal async Task<BuildProfile?> ResolveAsync(string root, bool importing, IProgress<ScanProgress>? progress, CancellationToken token, ArchiveCache? cache)
    {
        var path = Manifest(root);
        var identity = SeasonX;
        var exe = Path.Combine(root, Client);
        if (!File.Exists(path))
        {
            path = Manifest(root, true);
            if ((!importing && !File.Exists(path)) || !File.Exists(exe)) return null;
            await using var source = File.OpenRead(exe);
            var detected = LegacyBuilds.Read(source, token);
            if (detected == null && !MatchesClient(source, exe)) return null;
            identity = detected ?? SeasonX;
            path = Manifest(root, identity != SeasonX);
        }
        bool legacy = identity != SeasonX;
        if (File.Exists(path))
        {
            var files = JsonSerializer.Deserialize<CatalogFile[]>(await File.ReadAllBytesAsync(path, token));
            // Never use paths from the JSON without comparing to the actual inventory.
            if (files == null || files.Any(f => f == null || f.Bytes <= 0 || f.Sha256?.Length != 64)
                || !Inventory(root, legacy).SequenceEqual(files.Select(f => f.Path), StringComparer.OrdinalIgnoreCase))
                throw new InvalidDataException("The game file list differs from the first import. Restore the original archives and signatures.");
            return new(identity, LegacyBuilds.EventFor(identity), Client, files);
        }
        if (!importing) return null;

        var inventory = Inventory(root, legacy);
        var entries = inventory.Select(file =>
            new CatalogFile(file, new FileInfo(Path.Combine(root, file)).Length, "")).ToArray();
        if (entries.FirstOrDefault(file => file.Bytes <= 0) is { } empty)
            throw new InvalidDataException($"Empty game file: {empty.Path}");
        var checks = await BuildInspector.ScanAsync(root, entries, true, progress, token, cache, importing: true);
        if (checks.FirstOrDefault(file => file.State != FileCheckState.HashMatched) is { } failure)
            throw new InvalidDataException($"Could not record {failure.Expected.Path}. {failure.Detail}");
        var catalog = checks.Select(check => check.Expected).ToArray();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temporary, JsonSerializer.SerializeToUtf8Bytes(catalog), token);
            token.ThrowIfCancellationRequested();
            File.Move(temporary, path);
        }
        finally { File.Delete(temporary); }
        return new(identity, LegacyBuilds.EventFor(identity), Client, catalog);
    }
}
