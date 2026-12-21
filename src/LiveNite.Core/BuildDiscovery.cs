using System.Diagnostics;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace LiveNite.Core;

public static class BuildDiscovery
{
    // Only traverse the user-selected tree. Do not follow links or enter game data.
    public static IEnumerable<string> Find(string folder, CancellationToken token)
    {
        var pending = new Stack<string>();
        pending.Push(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)));
        var options = new EnumerationOptions { IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System | FileAttributes.Hidden };
        while (pending.TryPop(out var dir))
        {
            token.ThrowIfCancellationRequested();
            if (File.Exists(Path.Combine(dir, RecordedCatalog.Client)))
            {
                yield return dir;
                continue;
            }
            try
            {
                foreach (var child in Directory.EnumerateDirectories(dir, "*", options))
                {
                    token.ThrowIfCancellationRequested();
                    if (Path.GetFileName(child) is not ("Engine" or "FortniteGame")) pending.Push(child);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    public static async Task<BuildReport> ReadAsync(this BuildInspector inspector, string path, CancellationToken token)
    {
        var result = await inspector.InspectAsync(path, cancellationToken: token).ConfigureAwait(false);
        if (result.Profile != null) return result;
        return await Task.Run(async () =>
        {
            var root = result.Root;
            var file = Path.Combine(root, RecordedCatalog.Client);
            if (!File.Exists(file) || !Directory.Exists(Path.Combine(root,"Engine"))) return result;
            try
            {
                string? embedded = null;
                if (inspector.Recorded is { } x && (File.Exists(x.Manifest(root)) || File.Exists(x.Manifest(root, true)))) return result;
                if (inspector.Recorded != null)
                {
                    await using var stream = File.OpenRead(file);
                    var detected = LegacyBuilds.Read(stream, token);
                    if (detected != null || RecordedCatalog.MatchesClient(stream, file, out embedded, token))
                    {
                        token.ThrowIfCancellationRequested();
                        var identity = detected ?? RecordedCatalog.SeasonX;
                        var inventory = RecordedCatalog.Inventory(root, identity != RecordedCatalog.SeasonX);
                        stream.Position = 0;
                        var clientHash = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, token));
                        var files = inventory.Select((p,i) => new CatalogFile(p, new FileInfo(Path.Combine(root,p)).Length,
                            i == 0 ? clientHash : "")).ToArray();
                        if (files.Any(f => f.Bytes <= 0)) return result with { Error = "A game file is empty." };
                        var profile = new BuildProfile(identity, LegacyBuilds.EventFor(identity), RecordedCatalog.Client, files);
                        return new BuildReport(root, profile, files.Select((f,i) => new FileCheck(f,
                            i == 0 ? FileCheckState.HashMatched : FileCheckState.SizeMatched,
                            i == 0 ? "Client identified" : "Full check on first play")).ToArray(), DateTimeOffset.Now)
                            { PendingCatalog = true };
                    }
                }
                var paks = Path.Combine(root,"FortniteGame","Content","Paks");
                if (!Directory.Exists(paks) || !Directory.EnumerateFiles(paks,"*.pak").Any()) return result;
                using var pe = new PEReader(File.OpenRead(file));
                if (pe.PEHeaders.CoffHeader.Machine != Machine.Amd64 || pe.PEHeaders.IsDll) return result;
                var info = FileVersionInfo.GetVersionInfo(file);
                var label = embedded ?? Identify($"{info.ProductVersion} {info.FileVersion}", Path.GetFileName(root));
                // A directory name alone must never grant permission to launch a client.
                return label == null ? result : result with { LibraryVersion = label };
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or BadImageFormatException)
            { return result with { Error = e.Message }; }
        }, token).ConfigureAwait(false);
    }

    public static string? Identify(string metadata, string folder)
    {
        var m = Regex.Match(metadata, @"Release-(\d{1,2}\.\d{1,2}(?:\.\d{1,2})?)(?![\d.])", RegexOptions.IgnoreCase);
        if (!m.Success) m = Regex.Match(folder, @"(?<![\d.])(?:v)?(\d{1,2}\.\d{1,2}(?:\.\d{1,2})?)(?![\d.])", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value switch { "4.50" => "4.5", var v => v } : null;
    }

    // Each FortForge build has a permanent page. Some versions are listed more than once:
    // 4.5 must be CL 4159770, the build LiveNite plays, and 32.11 is the one listed with its event.
    private static readonly Dictionary<string, string> FortForge = new()
    {
        ["4.5"] = "a0e18e8a-6c2f-4259-b514-85dbed080456",
        ["5.30"] = "0e6989db-7631-4c38-b687-774c55a383ed",
        ["5.41"] = "85316c09-21c8-4cd3-a4a0-f99e5c805922",
        ["6.21"] = "773161e6-c567-479e-869b-a7538a33ab94",
        ["7.10"] = "bfeb4d10-4a66-41ea-bbfb-e321dba74f6c",
        ["7.20"] = "d263d360-627c-470b-b89f-c2677a823515",
        ["7.30"] = "839b239b-4a94-4559-9ca2-d658493ced6c",
        ["8.51"] = "a714418b-4171-42cf-ba01-04d0b5e42a5c",
        ["9.40"] = "672c6495-4458-441e-b855-4e79a6ca63e7",
        ["10.40"] = "88a72c52-c36d-4d72-98af-780e2edfc1ef",
        ["11.30"] = "9170eaa1-b53d-4374-929c-f3546869d2dd",
        ["11.31"] = "8c79049c-8173-4623-b921-f93c6e60c79d",
        ["12.41"] = "8d08445d-5862-4c16-b4ad-49cfe84d794d",
        ["12.61"] = "7c2b9515-949b-46b4-a6bb-00fefc1306f7",
        ["14.60"] = "564d4689-db2a-44d4-87c0-8a464929dca9",
        ["15.10"] = "544ce049-61ba-4f58-bcbc-c013ebcb3bb4",
        ["16.00"] = "fb343020-4dae-4c69-ab16-511ef525ddda",
        ["17.30"] = "911ce59c-da59-4ee1-989c-dba9110f7e49",
        ["17.50"] = "895e2220-bf49-4ea4-a8db-a52ff699af73",
        ["18.40"] = "ce508e2c-a69c-4ddc-9d63-49d1013cb7d5",
        ["19.00"] = "91c64a49-cb15-404f-83a0-704ed85f98ba",
        ["19.01"] = "2442fe98-cbbb-45c0-8db0-927c9d706d22",
        ["20.40"] = "4a69e13d-476f-49cf-9c3f-2c8f565d294b",
        ["22.40"] = "9e2cc16b-f841-4639-81c7-4621ddfb2253",
        ["23.10"] = "f7a013b2-dfe8-4a0b-93ee-121292909616",
        ["27.11"] = "242931f8-9abf-487a-b3ff-4f1cc775a3bf",
        ["28.01.01"] = "02a8bbf8-ebd2-4412-b64e-39ed8d6bdb42",
        ["28.30"] = "48d3ac1b-baae-49f0-9353-1264114de009",
        ["29.40"] = "4fbbc230-c28a-425c-96b0-a89d8679b519",
        ["30.40"] = "b62d9559-9608-4d43-ad46-8cb1c39e1366",
        ["31.30"] = "20c689ad-5169-427b-a985-ae1f24651b1e",
        ["31.41"] = "57280090-9805-4114-ba1d-3dfa5df64690",
        ["32.11"] = "71e125a9-748d-4695-9afc-a42a1e068802",
        ["33.11"] = "aff56071-9119-4dce-8fe8-7b1c647afff7",
        ["33.30"] = "091f4198-6c31-45ed-a46b-ba932f72a624",
        ["34.40"] = "79f6cb57-2b07-4214-a944-04ef394be7ad",
        ["35.20"] = "58945e35-9354-436e-a8eb-1ca3d10dcbd6",
        ["36.30"] = "e48aec4d-5aa2-4af8-8515-d83d0d386009",
        ["37.31"] = "21f25e83-01c5-4c1a-ab3d-2a689cf4d804",
        ["37.51"] = "10d9c479-67ca-460e-85d5-876ae692f11b",
        ["38.11"] = "c2359619-2f35-415a-9800-c580d680294f",
        ["39.00"] = "198f91fc-7b8a-420f-baef-9b96ea127ba5",
        ["39.11"] = "8fb1dd6c-8657-42ee-b98b-cc71f13028b0",
        ["39.50"] = "29e38dc2-5f05-4a57-b9de-bcc229753e40",
        ["39.51"] = "d8a0e37d-e777-448a-99da-b65d8c7f7f36",
        ["40.41"] = "a6d41a48-d5da-4ad0-9f47-7620e9d1b9dc",
        ["41.30"] = "f780e8e1-9e55-4b2e-a37c-acb86ad5e926",
        ["43.11"] = "124467d5-7b6a-4d61-bd5a-b471ad9dcf3c",
    };

    public static bool HasDownload(string version) => FortForge.ContainsKey(version);

    public static Uri Download(string version) => new("https://fortforge.co.uk/builds"
        + (FortForge.TryGetValue(version, out var id) ? "/" + id : ""));
}