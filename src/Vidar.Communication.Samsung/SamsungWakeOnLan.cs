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

    public static async Task SendAsync(string mac)
    {
        var packet = BuildMagicPacket(mac);
        using var udp = new UdpClient { EnableBroadcast = true };
        await udp.SendAsync(packet, packet.Length, new IPEndPoint(IPAddress.Broadcast, 9));
    }
}
