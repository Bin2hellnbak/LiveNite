using System.Net.Http.Json;
using System.Text.Json;
using LiveNite.Core;

namespace LiveNite.Backend.PrivateServer;

public sealed record LockerStyle(string Channel, string Active);

// What the player has equipped, independent of the game version. Slots the player never changed are absent.
// An empty value means the player chose to have nothing there.
public sealed record Locker
{
    public static readonly string[] Single =
        ["Character", "Backpack", "Pickaxe", "Glider", "SkyDiveContrail", "MusicPack", "LoadingScreen"];
    public const int Emotes = 6;
    public const int Wraps = 7;
    public const string BannerIcon = "BannerIcon";
    public const string BannerColor = "BannerColor";

    public Dictionary<string, string> Slots { get; init; } = [];
    public Dictionary<string, LockerStyle[]> Styles { get; init; } = [];

    public string? this[string slot] => Slots.GetValueOrDefault(slot);
}

public sealed class LockerStore(string dataDirectory)
{
    private static readonly JsonSerializerOptions Format = new(JsonSerializerOptions.Web) { WriteIndented = true };

    public string FilePath { get; } = Path.Combine(dataDirectory, "locker.json");

    // Null when nothing has been saved yet or the file cannot be read.
    public Locker? Load()
    {
        try
        {
            return JsonSerializer.Deserialize<Locker>(File.ReadAllText(FilePath), Format)
                is { Slots: not null, Styles: not null } saved ? saved : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public void Save(Locker locker)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var temporary = $"{FilePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(locker, Format));
            File.Move(temporary, FilePath, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}

// The login server starts every session from a blank locker built into its program and overwrites the saved one.
// Equip the player's own choices through its normal commands, then keep whatever they change while playing.
internal sealed class LockerSync(LockerStore store, string profileFile, BuildIdentity build, string player, int port)
{
    private readonly bool modern = UsesLockerItem(build.Version);
    private readonly string[] random = RandomSlots(build.Version);
    private readonly DateTime startedAt = DateTime.UtcNow;
    private Locker saved = store.Load() ?? new();
    private Locker? seen;
    private DateTime stamp;

    // Season 12 moved equipped items from account fields into a locker item. The two are never kept in step.
    // Checked in the games themselves: 11.30 only knows the account fields, 12.41 only the locker item.
    internal static bool UsesLockerItem(string version) => int.TryParse(version.Split('.')[0], out int season) && season >= 12;

    // Random is a choice in the game's menus rather than an item the server owns. Season 5 and later have it for
    // every slot. 4.5's files have it for every slot except music.
    internal static string[] RandomSlots(string version) => int.TryParse(version.Split('.')[0], out int season) ? season switch
    {
        >= 5 => [.. Locker.Single, "Dance", "ItemWrap"],
        4 => [.. Locker.Single.Where(slot => slot != "MusicPack")],
        _ => []
    } : [];

    // Earlier LiveNite versions left the last session's choices in the server's file. Rescue them once.
    public void AdoptPrevious()
    {
        if (File.Exists(store.FilePath) || !TryRead(profileFile, out var document)) return;
        using (document)
        {
            var found = new Locker();
            foreach (bool format in new[] { false, true })
            {
                var old = Read(document!.RootElement, format);
                foreach (var (slot, item) in old.Slots)
                    if (item.Length > 0 && !IsDefault(item)) found.Slots[slot] = item;
                foreach (var (item, styles) in old.Styles)
                    if (found.Slots.ContainsValue(item)) found.Styles[item] = styles;
            }
            if (found.Slots.Count == 0) return;
            store.Save(found);
            saved = found;
        }
    }

    public async Task<int> ApplyAsync(CancellationToken token)
    {
        using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false })
        {
            BaseAddress = new Uri($"http://127.0.0.1:{port}/fortnite/api/game/v2/profile/{player}/client/")
        };
        // The server picks its season from this header.
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
            $"Fortnite/++Fortnite+Release-{build.Version}-CL-{build.Changelist} Windows/10");

        using var before = await SendAsync(client, "QueryProfile", new { }, -1, token).ConfigureAwait(false);
        var profile = Profile(before);
        int revision = Revision(before);
        int count = 0;
        seen = Read(profile, modern);
        foreach (var (command, body) in Commands(profile, saved, modern, random))
        {
            using var reply = await SendAsync(client, command, body, revision, token).ConfigureAwait(false);
            revision = Revision(reply);
            count++;
        }
        if (count == 0) return 0;
        using var after = await SendAsync(client, "QueryProfile", new { }, -1, token).ConfigureAwait(false);
        seen = Read(Profile(after), modern);
        return count;
    }

    // True when the player changed something. The server rewrites its file often, so compare the contents.
    public bool Observe()
    {
        var written = File.GetLastWriteTimeUtc(profileFile);
        if (written == stamp || written < startedAt || !TryRead(profileFile, out var document)) return false;
        using (document)
        {
            var now = Read(document!.RootElement, modern);
            var updated = seen is null ? null : Merge(saved, seen, now);
            if (updated is not null)
            {
                store.Save(updated);
                saved = updated;
            }
            stamp = written;
            seen = now;
            return updated is not null;
        }
    }

    // Only a slot the player changed replaces the saved one. An item this version lacks stays saved for the others.
    internal static Locker? Merge(Locker saved, Locker before, Locker now)
    {
        var slots = new Dictionary<string, string>(saved.Slots);
        var styles = new Dictionary<string, LockerStyle[]>(saved.Styles);
        bool changed = false;
        foreach (var (slot, item) in now.Slots)
        {
            bool moved = before[slot] != item;
            if (moved)
            {
                slots[slot] = item;
                changed = true;
            }
            if (now.Styles.TryGetValue(item, out var style)
                && (moved || !style.SequenceEqual(before.Styles.GetValueOrDefault(item) ?? [])))
            {
                styles[item] = style;
                changed = true;
            }
        }
        return changed ? new Locker { Slots = slots, Styles = styles } : null;
    }

    internal static Locker Read(JsonElement profile, bool modern)
    {
        var result = new Locker();
        if (!Find(profile, out var stats, "stats", "attributes") || !Find(profile, out var items, "items")) return result;
        JsonElement locker = default, slots = default;
        if (modern && !(LockerKey(stats) is { } key && Find(items, out locker, key, "attributes")
            && Find(locker, out slots, "locker_slots_data", "slots"))) return result;

        foreach (var slot in Locker.Single)
        {
            if (modern ? Find(slots, out var value, slot, "items") && value.ValueKind == JsonValueKind.Array && value.GetArrayLength() > 0
                    && (value = value[0]).ValueKind == JsonValueKind.String
                : Find(stats, out value, "favorite_" + slot.ToLowerInvariant()) && value.ValueKind == JsonValueKind.String)
            {
                Add(slot, value.GetString()!, styled: true);
            }
        }
        AddRow("Dance", "favorite_dance", Locker.Emotes);
        AddRow("ItemWrap", "favorite_itemwraps", Locker.Wraps);
        var banner = modern ? locker : stats;
        if (Find(banner, out var icon, modern ? "banner_icon_template" : "banner_icon") && icon.ValueKind == JsonValueKind.String)
            result.Slots[Locker.BannerIcon] = icon.GetString()!;
        if (Find(banner, out var color, modern ? "banner_color_template" : "banner_color") && color.ValueKind == JsonValueKind.String)
            result.Slots[Locker.BannerColor] = color.GetString()!;
        return result;

        void AddRow(string name, string old, int length)
        {
            if (!(modern ? Find(slots, out var row, name, "items") : Find(stats, out row, old)) || row.ValueKind != JsonValueKind.Array) return;
            int index = 0;
            foreach (var value in row.EnumerateArray().Take(length))
                Add($"{name}{index++}", value.ValueKind == JsonValueKind.String ? value.GetString()! : "", styled: false);
        }

        void Add(string slot, string key, bool styled)
        {
            // Some servers give items random keys. The template is the same everywhere.
            bool known = Find(items, out var item, key);
            var template = known && Find(item, out var id, "templateId") && id.ValueKind == JsonValueKind.String ? id.GetString()! : key;
            result.Slots[slot] = template;
            if (known && styled && Styles(item) is { Length: > 0 } styles) result.Styles[template] = styles;
        }
    }

    internal static List<(string Command, object Body)> Commands(JsonElement profile, Locker wanted, bool modern, string[] random)
    {
        var commands = new List<(string, object)>();
        var current = Read(profile, modern);
        if (!Find(profile, out var items, "items") || !Find(profile, out var stats, "stats", "attributes")) return commands;
        var locker = LockerKey(stats);
        if (modern && locker is null) return commands;

        Dictionary<string, string>? keys = null;
        foreach (var (slot, item) in wanted.Slots)
        {
            if (slot is Locker.BannerIcon or Locker.BannerColor) continue;
            var name = slot.TrimEnd('0', '1', '2', '3', '4', '5', '6');
            bool row = name is "Dance" or "ItemWrap";
            if (!row && !Locker.Single.Contains(slot)) continue;
            int index = row && int.TryParse(slot[name.Length..], out int number) ? number : 0;

            var key = item;
            if (item.Length > 0 && !Find(items, out _, item))
            {
                keys ??= items.EnumerateObject().Where(entry => Find(entry.Value, out var id, "templateId") && id.ValueKind == JsonValueKind.String)
                    .GroupBy(entry => entry.Value.GetProperty("templateId").GetString()!, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(group => group.Key, group => group.First().Name, StringComparer.OrdinalIgnoreCase);
                // The server does not have this item. Leave the slot alone and keep the saved choice.
                if (keys.TryGetValue(item, out var found)) key = found;
                else if (!(random.Contains(name) && IsRandom(item))) continue;
            }

            object[] variants = [];
            bool restyle = false;
            if (!row && key.Length > 0 && wanted.Styles.TryGetValue(item, out var styles) && Find(items, out var owned, key))
            {
                // The server matches styles by position, so send them in its own order.
                var existing = Styles(owned);
                var chosen = existing.Select(style => style with
                {
                    Active = styles.FirstOrDefault(s => s.Channel.Equals(style.Channel, StringComparison.OrdinalIgnoreCase))?.Active ?? style.Active
                }).ToArray();
                restyle = !chosen.SequenceEqual(existing);
                variants = [.. chosen.Select(style => new { channel = style.Channel, active = style.Active })];
            }
            if (current[slot] == item && !restyle) continue;
            commands.Add(modern
                ? ("SetCosmeticLockerSlot", new { lockerItem = locker, category = name, itemToSlot = key, slotIndex = index, variantUpdates = variants })
                : ("EquipBattleRoyaleCustomization", new { slotName = name, itemToSlot = key, indexWithinSlot = index, variantUpdates = variants }));
        }

        if (wanted[Locker.BannerIcon] is { Length: > 0 } icon && wanted[Locker.BannerColor] is { Length: > 0 } color
            && (current[Locker.BannerIcon] != icon || current[Locker.BannerColor] != color))
        {
            commands.Add(modern
                ? ("SetCosmeticLockerBanner", new { lockerItem = locker, bannerIconTemplateName = icon, bannerColorTemplateName = color })
                : ("SetBattleRoyaleBanner", new { homebaseBannerIconId = icon, homebaseBannerColorId = color }));
        }
        return commands;
    }

    private static LockerStyle[] Styles(JsonElement item)
        => Find(item, out var variants, "attributes", "variants") && variants.ValueKind == JsonValueKind.Array
            ? [.. variants.EnumerateArray()
                .Where(style => Find(style, out var channel, "channel") && channel.ValueKind == JsonValueKind.String
                    && Find(style, out var active, "active") && active.ValueKind == JsonValueKind.String)
                .Select(style => new LockerStyle(style.GetProperty("channel").GetString()!, style.GetProperty("active").GetString()!))]
            : [];

    private static string? LockerKey(JsonElement stats)
    {
        if (!Find(stats, out var loadouts, "loadouts") || loadouts.ValueKind != JsonValueKind.Array || loadouts.GetArrayLength() == 0) return null;
        int index = Find(stats, out var active, "active_loadout_index") && active.ValueKind == JsonValueKind.Number
            && active.TryGetInt32(out int number) && number >= 0 && number < loadouts.GetArrayLength() ? number : 0;
        return loadouts[index].ValueKind == JsonValueKind.String ? loadouts[index].GetString() : null;
    }

    private static bool IsRandom(string item) => item.EndsWith("_random", StringComparison.OrdinalIgnoreCase) && item.Contains(':');

    private static bool IsDefault(string item) => item.EndsWith(":DefaultPickaxe", StringComparison.OrdinalIgnoreCase)
        || item.EndsWith(":DefaultGlider", StringComparison.OrdinalIgnoreCase) || item.EndsWith(":eid_dancemoves", StringComparison.OrdinalIgnoreCase)
        || item.EndsWith("_DefaultMusic", StringComparison.OrdinalIgnoreCase) || item is "StandardBanner1" or "DefaultColor1";

    private static bool Find(JsonElement element, out JsonElement value, params ReadOnlySpan<string> path)
    {
        value = element;
        foreach (var name in path)
            if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(name, out value)) return false;
        return true;
    }

    // The server may be writing the file. The next check reads it again.
    private static bool TryRead(string file, out JsonDocument? document)
    {
        document = null;
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            document = JsonDocument.Parse(stream);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
    }

    private static async Task<JsonDocument> SendAsync(HttpClient client, string command, object body, int revision, CancellationToken token)
    {
        using var reply = await client.PostAsJsonAsync($"{command}?profileId=athena&rvn={revision}", body, token).ConfigureAwait(false);
        reply.EnsureSuccessStatusCode();
        await using var stream = await reply.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        return await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
    }

    private static int Revision(JsonDocument reply)
        => Find(reply.RootElement, out var value, "profileRevision") && value.ValueKind == JsonValueKind.Number ? value.GetInt32() : -1;

    private static JsonElement Profile(JsonDocument reply)
    {
        if (Find(reply.RootElement, out var changes, "profileChanges") && changes.ValueKind == JsonValueKind.Array)
            foreach (var change in changes.EnumerateArray())
                if (Find(change, out var profile, "profile")) return profile;
        throw new InvalidDataException("The login server did not return a locker.");
    }
}
