using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using LiveNite.Backend;
using LiveNite.Core;

namespace LiveNite;

// Playlist is the host's choice, so a player who joins sees it selected in the lobby. Hosts on older
// LiveNite versions do not send it.
internal sealed record LanGame(string Address, string Name, string Version, int Changelist,
    string Catalog, int Players, string Status, MatchPlaylist? Playlist = null)
{
    public bool Joinable => Status is "Waiting" or "Loading" or "Battle bus" or "On the island";
    // Local catalogs are per-installation baselines, not network build IDs.
    // The local session host still verifies each PC against its own catalog.
    public string? JoinMismatch(BuildProfile? local)
    {
        if (local == null || local.Identity.Version != Version)
            return $"Select Fortnite {Version} in Library to join.";
        if (local.Identity.Changelist != Changelist)
            return $"Host requires Fortnite {Version} CL {Changelist}. Your build is {local.Identity.BuildLabel}.";
        if (LegacyBuilds.IsLocal(local.Identity)) return null;
        return string.Equals(BuildStamp.FromProfile(local).CatalogSha256, Catalog, StringComparison.OrdinalIgnoreCase)
            ? null : "Build files differ from the host. Check your installation in Diagnostics.";
    }
}

internal enum LanState { Unavailable, Offline, Lan, Radmin }

// Private hosts send one small announcement per local subnet. Browsers never
// probe other computers or accept a destination address from a message.
internal sealed class LanDiscovery : IDisposable
{
    private const int Port = 47777;
    private readonly Dictionary<string, (LanGame Game, long Seen)> hosts = new();
    private readonly byte[] packet = new byte[512];
    private UdpClient? listener;
    public bool Listening => listener != null;
    public IEnumerable<LanGame> Games => hosts.Values.Select(x => x.Game).OrderBy(x => x.Name).ThenBy(x => x.Address);

    private static readonly IPAddress VpnGroup = IPAddress.Parse("239.255.77.77");
    private LanInterface[] networks = [];
    private long nextRefresh;
    public LanState State => !Listening ? LanState.Unavailable : networks.Length == 0 ? LanState.Offline
        : networks.Any(n => n.Radmin) ? LanState.Radmin : LanState.Lan;

    private void RefreshNetworks()
    {
        nextRefresh = Environment.TickCount64 + 4000;
        var current = LanInterface.Active();
        foreach (var net in current.Except(networks).Where(n => n.Radmin))
        {
            try { listener!.JoinMulticastGroup(VpnGroup, net.Local); }
            catch (SocketException) { /* Directed broadcasts remain available. */ }
        }
        networks = current;
    }
    public static byte[]? Announcement(RuntimeSnapshot session, string player)
    {
        if (session.Mode != SessionMode.PrivateMatch || session.Phase == MatchPhase.Ended) return null;
        var panel = session.HostPanel;
        // Ready enables island controls only after a player has spawned.
        // The login service and game server are already available at Waiting.
        var status = session.Phase == MatchPhase.Starting ? "Starting" : panel?.GamePhase switch
            {
                1 => "Loading", 3 => "Battle bus", 4 => "On the island", 5 => "Round ended", _ => "Waiting"
            };
        var count = panel is { Connected: true } ? Math.Clamp(panel.Players, 0, 100) : -1;
        var name = string.Concat(player.Where(char.IsAsciiLetterOrDigit).Take(16));
        // Nobody plays on a server-only PC, so its player name would be misleading.
        if (session.ServerOnly) name = "Server";
        else if (name.Length == 0) name = "Player";
        var build = session.Build;
        var playlist = (int)(panel?.Setup?.Playlist ?? MatchPlaylist.Solo);
        return Encoding.ASCII.GetBytes(FormattableString.Invariant(
            $"LiveNite2|{name}|{build.Identity.Version}|{build.Identity.Changelist}|{build.CatalogSha256}|{count}|{status}|{playlist}"));
    }

    public static void Advertise(RuntimeSnapshot session, string player)
    {
        if (Announcement(session, player) is not { } message) return;
        try
        {
            foreach (var net in LanInterface.Active())
            {
                try
                {
                    using var sender = new UdpClient(new IPEndPoint(net.Local, 0)) { EnableBroadcast = true, Ttl = 1 };
                    try { sender.Send(message, message.Length, new IPEndPoint(net.Broadcast, Port)); }
                    catch (SocketException) { }
                    if (net.Radmin)
                    {
                        // A second transport for VPNs which filter directed broadcasts.
                        sender.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, net.Local.GetAddressBytes());
                        sender.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 1);
                        sender.Send(message, message.Length, new IPEndPoint(VpnGroup, Port));
                    }
                }
                catch (SocketException) { /* Another adapter may still work. */ }
            }
        }
        catch (NetworkInformationException) { }
        catch (SocketException) { }
    }

    public void Listen()
    {
        if (Listening) return;
        try
        {
            listener = new UdpClient(new IPEndPoint(IPAddress.Any, Port));
            listener.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.PacketInformation, true);
            listener.Client.Blocking = false;
            RefreshNetworks();
        }
        catch (SocketException) { Dispose(); }
    }

    public bool Poll()
    {
        if (listener == null) return false;
        bool changed = false;
        long now = Environment.TickCount64;
        if (now >= nextRefresh) RefreshNetworks();
        foreach (var old in hosts.Where(pair => now - pair.Value.Seen > 6500).ToArray())
            changed |= hosts.Remove(old.Key);
        try
        {
            if (!listener.Client.Poll(0, SelectMode.SelectRead)) return changed;

            for (int i = 0; i < 32 && listener.Client.Poll(0, SelectMode.SelectRead); i++)
            {
                EndPoint endpoint = new IPEndPoint(IPAddress.Any, 0);
                int size;
                SocketFlags flags = SocketFlags.None;
                IPPacketInformation info;
                try { size = listener.Client.ReceiveMessageFrom(packet, 0, packet.Length, ref flags, ref endpoint, out info); }
                catch (SocketException e) when (e.SocketErrorCode == SocketError.MessageSize) { continue; }
                var address = ((IPEndPoint)endpoint).Address;
                if (size is 0 or > 200 || !networks.Any(n => n.Accepts(address, info.Interface))) continue;
                var parts = Encoding.ASCII.GetString(packet, 0, size).Split('|');
                // LiveNite2 adds the playlist. Older hosts still send LiveNite1.
                MatchPlaylist? playlist = null;
                if (parts is ["LiveNite2", _, _, _, _, _, _, var chosen])
                {
                    if (!int.TryParse(chosen, out int value) || !Enum.IsDefined((MatchPlaylist)value)) continue;
                    playlist = (MatchPlaylist)value;
                }
                else if (parts is not ["LiveNite1", _, _, _, _, _, _]) continue;
                if (parts[1].Length is 0 or > 16 || !parts[1].All(char.IsAsciiLetterOrDigit) ||
                    parts[2].Length is 0 or > 12 || !parts[2].All(c => char.IsAsciiDigit(c) || c == '.') ||
                    !int.TryParse(parts[3], out int cl) || cl <= 0 ||
                    parts[4].Length != 64 || !parts[4].All(char.IsAsciiHexDigit) ||
                    !int.TryParse(parts[5], out int count) || count is < -1 or > 100 ||
                    parts[6] is not ("Starting" or "Loading" or "Waiting" or "Battle bus" or "On the island" or "Round ended")) continue;
                var key = address.ToString();
                var game = new LanGame(key, parts[1], parts[2], cl, parts[4], count, parts[6], playlist);
                bool known = hosts.TryGetValue(key, out var old);
                if (!known && hosts.Count >= 32) continue;
                changed |= !known || old.Game != game;
                hosts[key] = (game, now);
            }
        }
        catch (SocketException ex) when (ex.SocketErrorCode == SocketError.WouldBlock) { }
        catch (SocketException) { Dispose(); return true; }
        catch (NetworkInformationException) { }
        return changed;
    }

    public void Dispose()
    {
        listener?.Dispose();
        listener = null;
        networks = [];
        hosts.Clear();
    }
}
