using System.Net;
using System.Net.Sockets;

namespace Vidar.Communication.CalDav;

// The server address as a user types it. The password travels with every request (Basic
// authentication), so plain HTTP is only accepted where the request stays in the home network.
public static class CalDavAddress
{
    public static bool TryParse(string? input, out Uri server, out string error)
    {
        server = null!;
        error = "";
        var text = input?.Trim() ?? "";
        if (text.Length == 0)
        {
            error = "The server address is required";
            return false;
        }
        if (!text.Contains("://", StringComparison.Ordinal)) text = "https://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Host.Length == 0
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            error = "The server address is not a web address (for example https://cloud.example.com)";
            return false;
        }
        if (uri.Scheme == Uri.UriSchemeHttp && !IsPrivateHost(uri.Host))
        {
            error = "Without https the password would cross the internet unprotected. Use an https address; " +
                    "plain http is only accepted for a server in the home network.";
            return false;
        }
        server = uri;
        return true;
    }

    /// <summary>An address of a private network, or a name that only resolves inside one.</summary>
    public static bool IsPrivateHost(string host)
    {
        if (IPAddress.TryParse(host.Trim('[', ']'), out var ip))
        {
            if (IPAddress.IsLoopback(ip)) return true;
            if (ip.AddressFamily == AddressFamily.InterNetworkV6)
                return ip.IsIPv6LinkLocal || ip.IsIPv6UniqueLocal;
            var b = ip.GetAddressBytes();
            return b[0] == 10
                || (b[0] == 172 && b[1] is >= 16 and <= 31)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 169 && b[1] == 254);
        }
        var name = host.TrimEnd('.').ToLowerInvariant();
        return name == "localhost" || !name.Contains('.')
            || name.EndsWith(".local", StringComparison.Ordinal)
            || name.EndsWith(".lan", StringComparison.Ordinal)
            || name.EndsWith(".internal", StringComparison.Ordinal)
            || name.EndsWith(".home.arpa", StringComparison.Ordinal);
    }
}
