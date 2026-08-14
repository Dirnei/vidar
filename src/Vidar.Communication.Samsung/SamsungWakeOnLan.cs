using System.Net;
using System.Net.Sockets;

namespace Vidar.Communication.Samsung;

// A Samsung TV in standby cannot be reached over the WebSocket, so power-on is a Wake-on-LAN
// magic packet to the TV's MAC (read from REST /api/v2/ as device.wifiMac at discovery).
public static class SamsungWakeOnLan
{
    public static byte[] BuildMagicPacket(string mac)
    {
        byte[] bytes;
        try
        {
            bytes = mac.Split(':', '-').Select(h => Convert.ToByte(h, 16)).ToArray();
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException)
        {
            throw new ArgumentException($"Invalid MAC address: {mac}", nameof(mac), ex);
        }
        if (bytes.Length != 6) throw new ArgumentException($"Invalid MAC address: {mac}", nameof(mac));

        var packet = new byte[102];
        for (var i = 0; i < 6; i++) packet[i] = 0xFF;
        for (var rep = 0; rep < 16; rep++) Array.Copy(bytes, 0, packet, 6 + rep * 6, 6);
        return packet;
    }

    /// <summary>Where to send the magic packet. 255.255.255.255 is link-local, so from a container
    /// on the compose bridge it never leaves that network; the TV's subnet broadcast and its unicast
    /// address do route out. The TV's netmask isn't discoverable from its REST API, and guessing one
    /// is how this got it wrong before (a /24 guess yields a plain host address on a /16 LAN), so
    /// send to the broadcast for both common prefixes rather than picking one. A handful of extra
    /// UDP datagrams is cheaper than being wrong.</summary>
    public static IReadOnlyList<string> WakeTargets(string? host)
    {
        var targets = new List<string> { "255.255.255.255" };

        if (!IPAddress.TryParse(host, out var ip)
            || ip.AddressFamily != AddressFamily.InterNetwork)
            return targets;

        foreach (var prefix in (ReadOnlySpan<int>)[24, 16])
        {
            var octets = ip.GetAddressBytes();
            for (var i = prefix / 8; i < 4; i++) octets[i] = 255;
            Add(new IPAddress(octets).ToString());
        }

        Add(ip.ToString()); // unicast: works whenever the router still holds an ARP entry
        return targets;

        void Add(string t)
        {
            if (!targets.Contains(t)) targets.Add(t);
        }
    }

    /// <param name="host">The TV's address, used to derive routable targets (see
    /// <see cref="WakeTargets"/>). Omit only when it isn't known.</param>
    public static async Task SendAsync(string mac, string? host = null)
    {
        var packet = BuildMagicPacket(mac);
        using var udp = new UdpClient { EnableBroadcast = true };
        foreach (var target in WakeTargets(host))
            await udp.SendAsync(packet, packet.Length, new IPEndPoint(IPAddress.Parse(target), 9));
    }
}
