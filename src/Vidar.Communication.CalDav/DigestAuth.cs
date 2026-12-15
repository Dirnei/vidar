using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;

namespace Vidar.Communication.CalDav;

// HTTP Digest authentication (RFC 7616, and RFC 2617 for servers that name no qop): what a
// server asks for in WWW-Authenticate, and the Authorization header that answers it.
public sealed record DigestChallenge(string Realm, string Nonce, string? Opaque, string Algorithm, bool Qop)
{
    /// <summary>The Digest challenge among the server's, or null when it offers none this client can answer.</summary>
    public static DigestChallenge? From(IEnumerable<AuthenticationHeaderValue> challenges)
    {
        foreach (var challenge in challenges)
        {
            if (!challenge.Scheme.Equals("Digest", StringComparison.OrdinalIgnoreCase) || challenge.Parameter is null) continue;
            var fields = Parse(challenge.Parameter);
            if (!fields.TryGetValue("realm", out var realm) || !fields.TryGetValue("nonce", out var nonce)) continue;
            var algorithm = fields.GetValueOrDefault("algorithm", "MD5").ToUpperInvariant();
            if (algorithm is not ("MD5" or "SHA-256")) continue;
            var qop = fields.TryGetValue("qop", out var offered)
                && offered.Split(',').Any(q => q.Trim().Equals("auth", StringComparison.OrdinalIgnoreCase));
            // A server that only offers auth-int wants the body hashed; none of the known ones does.
            if (fields.ContainsKey("qop") && !qop) continue;
            return new DigestChallenge(realm, nonce, fields.GetValueOrDefault("opaque"), algorithm, qop);
        }
        return null;
    }

    /// <summary>The Authorization parameter for one request. <paramref name="nonceCount"/> counts the
    /// requests answered with this nonce, starting at 1.</summary>
    public string Answer(string method, string uri, string user, string password, int nonceCount, string clientNonce)
    {
        var ha1 = Hash($"{user}:{Realm}:{password}");
        var ha2 = Hash($"{method}:{uri}");
        var nc = nonceCount.ToString("x8");
        var response = Qop
            ? Hash($"{ha1}:{Nonce}:{nc}:{clientNonce}:auth:{ha2}")
            : Hash($"{ha1}:{Nonce}:{ha2}");

        var header = new StringBuilder()
            .Append($"username=\"{Escape(user)}\", realm=\"{Escape(Realm)}\", nonce=\"{Escape(Nonce)}\", uri=\"{Escape(uri)}\"")
            .Append($", algorithm={Algorithm}, response=\"{response}\"");
        if (Qop) header.Append($", qop=auth, nc={nc}, cnonce=\"{clientNonce}\"");
        if (Opaque is not null) header.Append($", opaque=\"{Escape(Opaque)}\"");
        return header.ToString();
    }

    public static string NewClientNonce() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));

    private string Hash(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        return Convert.ToHexStringLower(Algorithm == "SHA-256" ? SHA256.HashData(bytes) : MD5.HashData(bytes));
    }

    private static string Escape(string value) => value.Replace("\\", "\\\\").Replace("\"", "\\\"");

    // key=value pairs separated by commas; a value may be a quoted string containing commas.
    private static Dictionary<string, string> Parse(string parameter)
    {
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var i = 0;
        while (i < parameter.Length)
        {
            while (i < parameter.Length && (parameter[i] == ',' || char.IsWhiteSpace(parameter[i]))) i++;
            var equals = parameter.IndexOf('=', i);
            if (equals < 0) break;
            var key = parameter[i..equals].Trim();
            i = equals + 1;
            var value = new StringBuilder();
            if (i < parameter.Length && parameter[i] == '"')
            {
                for (i++; i < parameter.Length && parameter[i] != '"'; i++)
                {
                    if (parameter[i] == '\\' && i + 1 < parameter.Length) i++;
                    value.Append(parameter[i]);
                }
                i++;
            }
            else
            {
                for (; i < parameter.Length && parameter[i] != ','; i++) value.Append(parameter[i]);
            }
            fields[key] = value.ToString().Trim();
        }
        return fields;
    }
}
