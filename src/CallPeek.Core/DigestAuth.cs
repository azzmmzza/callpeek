using System.Security.Cryptography;
using System.Text;

namespace CallPeek.Core;

/// <summary>
/// HTTP Digest authentication (RFC 2617 / RFC 7616) as used by SIP.
/// Supports MD5 and SHA-256, with and without qop=auth.
/// </summary>
public static class DigestAuth
{
    /// <summary>Parses a WWW-Authenticate / Proxy-Authenticate header value into its parameters.</summary>
    public static Dictionary<string, string> ParseChallenge(string header)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // Strip the leading scheme ("Digest ").
        var trimmed = header.Trim();
        int sp = trimmed.IndexOf(' ');
        if (sp > 0 && trimmed[..sp].Equals("Digest", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed[(sp + 1)..];

        // Split on commas that are not inside quotes.
        var parts = new List<string>();
        var current = new StringBuilder();
        bool inQuotes = false;
        foreach (char c in trimmed)
        {
            if (c == '"') inQuotes = !inQuotes;
            if (c == ',' && !inQuotes)
            {
                parts.Add(current.ToString());
                current.Clear();
                continue;
            }
            current.Append(c);
        }
        if (current.Length > 0) parts.Add(current.ToString());

        foreach (var p in parts)
        {
            int eq = p.IndexOf('=');
            if (eq <= 0) continue;
            var key = p[..eq].Trim();
            var val = p[(eq + 1)..].Trim().Trim('"');
            result[key] = val;
        }
        return result;
    }

    private static string Hash(string algorithm, string input)
    {
        var bytes = Encoding.UTF8.GetBytes(input);
        byte[] digest = algorithm.StartsWith("SHA-256", StringComparison.OrdinalIgnoreCase)
            ? SHA256.HashData(bytes)
            : MD5.HashData(bytes);

        var sb = new StringBuilder(digest.Length * 2);
        foreach (byte b in digest) sb.Append(b.ToString("x2"));
        return sb.ToString();
    }

    /// <summary>
    /// Builds the Authorization / Proxy-Authorization header value answering <paramref name="challenge"/>.
    /// </summary>
    public static string BuildResponse(
        Dictionary<string, string> challenge,
        string username,
        string password,
        string method,
        string uri,
        int nonceCount)
    {
        challenge.TryGetValue("realm", out var realm);
        challenge.TryGetValue("nonce", out var nonce);
        challenge.TryGetValue("opaque", out var opaque);
        challenge.TryGetValue("qop", out var qop);
        challenge.TryGetValue("algorithm", out var algorithm);

        realm ??= "";
        nonce ??= "";
        algorithm = string.IsNullOrWhiteSpace(algorithm) ? "MD5" : algorithm.Trim();

        // A server may offer several qop values; we only implement "auth".
        string? chosenQop = null;
        if (!string.IsNullOrWhiteSpace(qop))
        {
            foreach (var candidate in qop.Split(','))
            {
                if (candidate.Trim().Equals("auth", StringComparison.OrdinalIgnoreCase))
                {
                    chosenQop = "auth";
                    break;
                }
            }
        }

        string ha1 = Hash(algorithm, $"{username}:{realm}:{password}");
        string ha2 = Hash(algorithm, $"{method}:{uri}");

        string cnonce = Guid.NewGuid().ToString("N")[..16];
        string nc = nonceCount.ToString("x8");

        string response = chosenQop is null
            ? Hash(algorithm, $"{ha1}:{nonce}:{ha2}")
            : Hash(algorithm, $"{ha1}:{nonce}:{nc}:{cnonce}:{chosenQop}:{ha2}");

        var sb = new StringBuilder();
        sb.Append("Digest username=\"").Append(username).Append('"');
        sb.Append(", realm=\"").Append(realm).Append('"');
        sb.Append(", nonce=\"").Append(nonce).Append('"');
        sb.Append(", uri=\"").Append(uri).Append('"');
        sb.Append(", response=\"").Append(response).Append('"');
        sb.Append(", algorithm=").Append(algorithm);
        if (chosenQop is not null)
        {
            sb.Append(", qop=").Append(chosenQop);
            sb.Append(", nc=").Append(nc);
            sb.Append(", cnonce=\"").Append(cnonce).Append('"');
        }
        if (!string.IsNullOrWhiteSpace(opaque))
            sb.Append(", opaque=\"").Append(opaque).Append('"');

        return sb.ToString();
    }
}
