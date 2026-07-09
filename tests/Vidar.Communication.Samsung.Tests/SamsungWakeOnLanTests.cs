using Vidar.Communication.Samsung;

namespace Vidar.Communication.Samsung.Tests;

public class SamsungWakeOnLanTests
{
    [Fact]
    public void MagicPacket_has_6xFF_then_16xMac()
    {
        var packet = SamsungWakeOnLan.BuildMagicPacket("AA:BB:CC:DD:EE:FF");
        Assert.Equal(102, packet.Length);
        Assert.All(packet[..6], b => Assert.Equal(0xFF, b));
        var mac = new byte[] { 0xAA, 0xBB, 0xCC, 0xDD, 0xEE, 0xFF };
        for (var rep = 0; rep < 16; rep++)
            Assert.Equal(mac, packet.Skip(6 + rep * 6).Take(6).ToArray());
    }

    [Fact]
    public void MagicPacket_accepts_dash_and_lowercase()
    {
        var packet = SamsungWakeOnLan.BuildMagicPacket("aa-bb-cc-dd-ee-ff");
        Assert.Equal(102, packet.Length);
        Assert.Equal(0xAA, packet[6]);
    }

    [Fact]
    public void MagicPacket_rejects_bad_mac() =>
        Assert.Throws<ArgumentException>(() => SamsungWakeOnLan.BuildMagicPacket("nope"));
}
