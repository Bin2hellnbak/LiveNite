using static LiveNite.Backend.Fortnite45.CookedPackage;

namespace LiveNite.Backend.Fortnite45;

public sealed record GeodeRange(int Start, bool IncludeStart, int End, bool IncludeEnd);
public sealed record GeodeKey(int Tick, string Name);
public sealed record GeodeAudio(string Sequence, string Cue, GeodeRange LocalRange);
public sealed record GeodeClip(string Name, GeodeRange ParentRange, int TicksPerSecond, GeodeRange LocalRange);

// Sequence ticks are observations in the original sequence's time domain.
// Only an engine can supply the current sequence position and the world state.
public sealed record GeodeSequence(
    string World, string StreamingLevel, string SequenceActor, string SequenceAsset,
    DateTime MapDefaultDate, IReadOnlyList<string> CalendarFlags, IReadOnlyList<string> ReplicationCallbacks,
    int TicksPerSecond, GeodeRange Playback, IReadOnlyList<GeodeKey> Keys,
    GeodeClip Audio, GeodeClip Camera, IReadOnlyList<GeodeAudio> AudioSections, int ParticleTracks)
{
    public static GeodeSequence Read(string root)
    {
        using var pak = File.OpenRead(Path.Combine(root, "FortniteGame", "Content", "Paks", "pakchunk0-WindowsClient.pak"));
        // Each pair locates a clear package header and its export data. Map exports
        // are stored separately and cannot be paired by physical adjacency.
        var terrain = new CookedPackage(pak, 198418432, 234190848,
            "BC08521EB66CE51FB0CB1C0DFC2DD1109056CE9EC4AB32F2395C764E6666B280",
            "736012A23B9E428507C5CAC085B32C978D613571089C9B4F4C62F2EA35AAC19E");
        var level = new CookedPackage(pak, 2806665216, 2806626304,
            "06B7DAFA5EDE3E6415A33B71A7FFDF7C8E00821F512F15EEA08FE08D234B3032",
            "6A40CF996923407D7B4225AA2853A76A15ABA1D6D1591177FCF1209BB36FE5CF");
        var script = new CookedPackage(pak, 2808655872, 2808715240,
            "AA4534F7667F43F02500052C78CA66BD0D98765B3E50378453585175E93A9E98",
            "BEF103CC81C5EFCD6F93A0FE728426B58DD067A5E6DB8E0FCC4B2B6D41C5A755");
        var camera = new CookedPackage(pak, 2808756224, 2808767530,
            "C22BE5B03E51DE1A5FF8B342A373321C16FEA0995EC401CF3C766495A8D544DC",
            "C790554602B2B2153BEB8E4E5CEE90F1D90ADA7D92AA9BAB565582F89E0934A9");
        var sequence = new CookedPackage(pak, 2808864768, 2808970281,
            "B07C16F04BEBDAE164FF8854B21363FCD7F01968F92F48862AE83867323281BB",
            "F57528DEB30946E994BCDE2DC3CFBEFB65E349C073547C29DABB44F566A43EFD");
        var audio = new CookedPackage(pak, 2814730240, 2814750833,
            "C9F6FBC1504BAA437A10C06313450E14D17BFF52D99D0E632CE1C2CA46618660",
            "84EDCB7D550317881E207A63FA77D9FEBF0E8971561B5D1AB7FF5FA82E0B7836");

        string world = terrain.Single("World").Name;
        string sublevel = level.Single("World").Name;
        string stream = terrain.AlwaysLoaded(sublevel);
        var actor = level.Single("LevelSequenceActor");
        var binding = level.LocalObject(level.Single("BP_GeodeScripting_C"), "LaunchRocketSequence");
        string asset = level.Name(level.Property(actor, "LevelSequence").Offset);
        Require(binding == actor &&
            asset.EndsWith("." + sequence.Single("LevelSequence").Name, StringComparison.Ordinal));

        var defaults = level.Exports.Single(x => x.Name == "Default__Athena_Gameplay_Geode_C");
        var date = new DateTime(level.Long(level.Property(defaults, "DateTime_LaunchEvent").Offset));
        string[] flags = ["EventFlag.BR_S4_Geode_Countdown", "EventFlag.BR_S4_Geode_Begin", "EventFlag.BR_S4_Geode_Over"];
        Require(flags.All(script.Contains));
        var callbacks = script.Exports.Where(x => x.Class == "Function" && x.Name.StartsWith("OnRep_", StringComparison.Ordinal))
            .Select(x => x.Name).ToArray();

        GeodeClip Child(string kind, CookedPackage child)
        {
            var section = sequence.Single(kind);
            string name = sequence.ObjectName(sequence.Property(section, "SubSequence"));
            Require(name == child.Single("LevelSequence").Name);
            return new(name, sequence.Range(sequence.Property(section, "SectionRange")), Rate(child), PlaybackOf(child));
        }

        return new(world, stream, actor.Name, asset, date, flags, callbacks, Rate(sequence),
            PlaybackOf(sequence), ReadKeys(sequence), Child("MovieSceneCinematicShotSection", audio),
            Child("MovieSceneSubSection", camera), [.. Sounds(sequence), .. Sounds(audio)],
            sequence.Exports.Count(x => x.Class == "MovieSceneParticleTrack"));
    }

    private static GeodeRange PlaybackOf(CookedPackage package) =>
        package.Range(package.Property(package.Single("MovieScene"), "PlaybackRange"));

    private static int Rate(CookedPackage package)
    {
        var rate = package.Property(package.Single("MovieScene"), "FrameResolution");
        // These packages serialize only Numerator. FFrameRate defaults Denominator to one.
        Require(rate.Tag == "FrameRate" && rate.Size == 37);
        return package.Int(package.Property(rate, "Numerator").Offset);
    }

    private static IEnumerable<GeodeAudio> Sounds(CookedPackage package)
    {
        string name = package.Single("LevelSequence").Name;
        return package.Exports.Where(x => x.Class == "MovieSceneAudioSection")
            .Select(x => new GeodeAudio(name, package.ObjectName(package.Property(x, "Sound")),
                package.Range(package.Property(x, "SectionRange"))))
            .OrderBy(x => x.LocalRange.Start);
    }

    private static GeodeKey[] ReadKeys(CookedPackage package)
    {
        var data = package.Property(package.Single("MovieSceneEventSection"), "EventData");
        var times = package.Property(data, "Times");
        var values = package.Property(data, "KeyValues");
        var (count, ticks) = package.StructArray(times, "FrameNumber");
        var (valueCount, payloads) = package.StructArray(values, "EventPayload");
        // All payloads here have an EventName and empty parameter data.
        const int stride = 106;
        Require(count == valueCount && times.Size == 53 + count * 4 && values.Size == 53 + count * stride);
        var result = new GeodeKey[count];
        for (int i = 0; i < count; i++)
        {
            int at = payloads + i * stride;
            Require(package.Name(at) == "EventName" && package.Name(at + 8) == "NameProperty");
            result[i] = new(package.Int(ticks + i * 4), package.Name(at + 25));
            Require(i == 0 || result[i].Tick >= result[i - 1].Tick);
        }
        return result;
    }
}

