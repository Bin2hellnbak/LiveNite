using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.RegularExpressions;

namespace LiveNite.Core;

public static class LegacyBuilds
{
    public static int Code(string version)
    {
        var pieces = version.Split('.');
        if (pieces.Length != 2 || !int.TryParse(pieces[0], out var major) || major is < 1 or > 99 ||
            pieces[1].Length is < 1 or > 2 || !int.TryParse(pieces[1].PadRight(2, '0'), out var minor)) return 0;
        return major * 100 + minor;
    }

    public static bool IsLocal(BuildIdentity id) => id == RecordedCatalog.SeasonX ||
        id.Changelist > 0 && Code(id.Version) is >= 100 and not 450 and not 1040;

    // Match a complete release and changelist together inside the client. Folder names
    // and the Library's looser display-only version hints cannot authorize a launch.
    public static BuildIdentity? Identify(string text)
    {
        var m = Regex.Match(text, @"\+\+Fortnite\+Release-(\d{1,2}\.\d{1,2})-CL-(\d{6,9})(?!\d)");
        if (!m.Success)
            m = Regex.Match(text, @"-(\d{6,9})\+\+\+Fortnite\+Release-(\d{1,2}\.\d{1,2})(?![\d.])", RegexOptions.CultureInvariant);
        if (!m.Success) return null;
        bool prefix = m.Value[0] == '-';
        var id = new BuildIdentity(m.Groups[prefix ? 2 : 1].Value, int.Parse(m.Groups[prefix ? 1 : 2].Value));
        return IsLocal(id) ? id : null;
    }

    internal static BuildIdentity? Read(FileStream stream, CancellationToken token)
    {
        stream.Position = 0;
        using var pe = new PEReader(stream, PEStreamOptions.LeaveOpen);
        if (pe.PEHeaders.CoffHeader.Machine != Machine.Amd64 || pe.PEHeaders.IsDll) return null;
        stream.Position = 0;
        var buffer = new byte[1024 * 1024];
        var wide = Encoding.Unicode.GetBytes("++Fortnite+Release-");
        int carry = 0, count;
        while ((count = stream.Read(buffer, carry, buffer.Length - carry)) > 0)
        {
            token.ThrowIfCancellationRequested();
            var span = buffer.AsSpan(0, carry + count);
            foreach (var unicode in new[] { false, true })
            {
                var remaining = span;
                while (true)
                {
                    int pos = remaining.IndexOf(unicode ? wide.AsSpan() : "++Fortnite+Release-"u8);
                    if (pos < 0) break;
                    var start = Math.Max(0, pos - (unicode ? 24 : 12));
                    if (remaining.Length - pos < 96 && stream.Position < stream.Length) break;
                    var bytes = remaining[start..Math.Min(remaining.Length, pos + 96)];
                    var tag = (unicode ? Encoding.Unicode : Encoding.ASCII).GetString(bytes);
                    if (Identify(tag) is { } id) return id;
                    remaining = remaining[(pos + 1)..];
                }
            }
            carry = Math.Min(span.Length, 128);
            span[^carry..].CopyTo(buffer);
        }
        return null;
    }

    public static EventProfile EventFor(BuildIdentity id)
    {
        var version = Versions.For(id);
        return new(version.Event, version.Date, version.Key == null ? "Standard matches only. No event trigger is available for this build."
            : $"Join the island, then use Start {version.Event} in the Play tab, or set a timer before you host.") { Key = version.Key };
    }
}
