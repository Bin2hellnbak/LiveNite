using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace LiveNite.Backend;

public sealed record LanInterface(IPAddress Local, IPAddress Mask, IPAddress Broadcast, int Index, bool Radmin)
{
    public static LanInterface? Create(string description, IPAddress ip, int prefix, int index)
    {
        if (ip.AddressFamily != AddressFamily.InterNetwork || prefix is < 8 or > 30) return null;
        var bytes = ip.GetAddressBytes();
        // Radmin assigns addresses outside RFC 1918. Never enable 26/8 on ordinary adapters.
        bool vpn = bytes[0] == 26 && index > 0 && description.Contains("Radmin VPN", StringComparison.OrdinalIgnoreCase);
        if (!vpn && !(bytes[0] == 10 || bytes[0] == 172 && bytes[1] is >= 16 and <= 31 && prefix >= 12 ||
            bytes[0] == 192 && bytes[1] == 168 && prefix >= 16)) return null;
        var mask = new byte[4];
        for (int i = 0; i < 4; i++)
        {
            mask[i] = (byte)(255 << (8 - Math.Clamp(prefix - 8*i, 0, 8)));
            bytes[i] |= (byte)~mask[i];
        }
        return new(ip, new IPAddress(mask), new IPAddress(bytes), index, vpn);
    }

    public bool Accepts(IPAddress source, int incomingIndex)
    {
        if (source.AddressFamily != AddressFamily.InterNetwork || source.Equals(Broadcast) ||
            source.Equals(Local) || (Radmin && incomingIndex != Index)) return false;
        var remote = source.GetAddressBytes();
        var mask = Mask.GetAddressBytes();
        var local = Local.GetAddressBytes();
        for (int i = 0; i < 4; i++)
            if ((remote[i] & mask[i]) != (local[i] & mask[i])) return false;
        return true;
    }

    public static LanInterface[] Active()
    {
        var result = new List<LanInterface>();
        try
        {
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != OperationalStatus.Up ||
                    adapter.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                try
                {
                    var props = adapter.GetIPProperties();
                    int index = props.GetIPv4Properties()?.Index ?? 0;
                    foreach (var ip in props.UnicastAddresses)
                        if (ip.Address.AddressFamily == AddressFamily.InterNetwork &&
                            Create(adapter.Description, ip.Address, ip.PrefixLength, index) is { } net) result.Add(net);
                }
                catch (NetworkInformationException) { }
            }
        }
        catch (NetworkInformationException) { }
        return result.OrderByDescending(n => n.Radmin).ToArray();
    }
}