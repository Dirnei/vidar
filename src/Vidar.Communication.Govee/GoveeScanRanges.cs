using System.Net;
using System.Net.Sockets;

namespace Vidar.Communication.Govee;

/// <summary>The addresses to search, and what was wrong with the ranges that were left out.</summary>
public sealed record GoveeScanPlan(IReadOnlyList<IPAddress> Addresses, IReadOnlyList<string> Errors);

// The "scanRanges" setting: comma-separated IPv4 ranges in CIDR form ("192.168.1.0/24"), or single
// addresses. Every address of a range gets one unicast scan, so a range is limited to /22
// (1022 addresses, about 5 s at the sweep's pace).
public static class GoveeScanRanges
{
    public const int LargestRangePrefix = 22;

    public static GoveeScanPlan Parse(string? setting)
    {
        var addresses = new List<IPAddress>();
        var seen = new HashSet<uint>();
        var errors = new List<string>();
        foreach (var part in (setting ?? "").Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!TryParseRange(part, out var hosts, out var error))
            {
                errors.Add(error);
                continue;
            }
            foreach (var host in hosts)
                if (seen.Add(ToUInt32(host))) addresses.Add(host);
        }
        return new GoveeScanPlan(addresses, errors);
    }

    /// <summary>The host addresses of one range: without network and broadcast address up to /30.</summary>
    public static bool TryParseRange(string range, out IReadOnlyList<IPAddress> hosts, out string error)
    {
        hosts = Array.Empty<IPAddress>();
        error = "";
        var text = range.Trim();
        var slash = text.IndexOf('/');
        var addressText = slash < 0 ? text : text[..slash];
        var prefix = 32;
        if (slash >= 0 && (!int.TryParse(text[(slash + 1)..], out prefix) || prefix is < 0 or > 32))
        {
            error = $"'{text}' is not a range (expected e.g. 192.168.1.0/24)";
            return false;
        }
        // IPAddress.TryParse also reads "1" or "192.168.1" as an address; require the dotted form.
        if (addressText.Count(c => c == '.') != 3 || !IPAddress.TryParse(addressText, out var address)
            || address.AddressFamily != AddressFamily.InterNetwork)
        {
            error = $"'{text}' is not an IPv4 range (expected e.g. 192.168.1.0/24)";
            return false;
        }
        if (prefix < LargestRangePrefix)
        {
            error = $"'{text}' is too large (at most /{LargestRangePrefix})";
            return false;
        }

        var mask = prefix == 0 ? 0u : uint.MaxValue << (32 - prefix);
        var network = ToUInt32(address) & mask;
        var broadcast = network | ~mask;
        var (first, last) = prefix >= 31 ? (network, broadcast) : (network + 1, broadcast - 1);
        var list = new List<IPAddress>((int)(last - first + 1));
        for (var value = first; ; value++)
        {
            list.Add(FromUInt32(value));
            if (value == last) break;
        }
        hosts = list;
        return true;
    }

    private static uint ToUInt32(IPAddress address)
    {
        var b = address.GetAddressBytes();
        return ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
    }

    private static IPAddress FromUInt32(uint value) =>
        new([(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value]);
}
