using System.Text.Json;

namespace LiveNite.Core;

public sealed record BuildIdentity(string Version, int Changelist)
{
    public string DisplayName => $"Fortnite {Version}";
    public string BuildLabel => $"CL {Changelist}";
}

public sealed record EventProfile(string Name, DateOnly Date, string RuntimeRequirement)
{
    public string? Key { get; init; }
}

public sealed record CatalogFile(string Path, long Bytes, string Sha256);

public sealed record BuildProfile(
    BuildIdentity Identity,
    EventProfile Event,
    string ClientPath,
    CatalogFile[] Files)
{
    public static BuildProfile LoadFortnite45()
    {
        using var manifest = typeof(BuildProfile).Assembly
            .GetManifestResourceStream("LiveNite.Core.Fortnite45.json")
            ?? throw new InvalidOperationException("The Fortnite 4.5 catalog is missing.");

        var profile = JsonSerializer.Deserialize<BuildProfile>(manifest, JsonSerializerOptions.Web)
            ?? throw new InvalidOperationException("The Fortnite 4.5 catalog is empty.");
        return profile with { Event = LegacyBuilds.EventFor(profile.Identity) };
    }
}
