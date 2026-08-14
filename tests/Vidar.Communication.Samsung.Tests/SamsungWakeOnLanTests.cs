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

    // ── Target selection ────────────────────────────────────────────────────
    // 255.255.255.255 is link-local: sent from a container on the compose bridge it never
    // reaches the TV's LAN. The subnet-directed broadcast and the unicast address do route,
    // so all three are used.

    [Fact]
    public void Targets_include_directed_broadcast_and_unicast_for_the_tv()
    {
        var targets = SamsungWakeOnLan.WakeTargets("10.1.31.153");
        Assert.Equal(
            new[] { "255.255.255.255", "10.1.31.255", "10.1.255.255", "10.1.31.153" },
            targets);
    }

    [Fact]
    public void Targets_cover_both_common_prefixes_because_the_mask_is_unknowable()
    {
        // Regression: assuming /24 produces 10.1.31.255, which on a /16 LAN is an ordinary host
        // address - the packet goes nowhere. Both must be covered.
        var targets = SamsungWakeOnLan.WakeTargets("10.1.31.153");
        Assert.Contains("10.1.31.255", targets);   // /24
        Assert.Contains("10.1.255.255", targets);  // /16
    }

    [Fact]
    public void Targets_derive_broadcast_per_subnet()
    {
        Assert.Contains("192.168.0.255", SamsungWakeOnLan.WakeTargets("192.168.0.5"));
        Assert.Contains("172.22.0.255", SamsungWakeOnLan.WakeTargets("172.22.0.20"));
    }

    [Fact]
    public void Targets_fall_back_to_global_broadcast_when_host_is_not_an_ipv4_address()
    {
        Assert.Equal(new[] { "255.255.255.255" }, SamsungWakeOnLan.WakeTargets("tv.local"));
        Assert.Equal(new[] { "255.255.255.255" }, SamsungWakeOnLan.WakeTargets(""));
        Assert.Equal(new[] { "255.255.255.255" }, SamsungWakeOnLan.WakeTargets(null));
    }

    [Fact]
    public void Targets_never_duplicate_the_global_broadcast()
    {
        var targets = SamsungWakeOnLan.WakeTargets("255.255.255.255");
        Assert.Equal(targets.Distinct(), targets);
    }
}
