using System.Text;

namespace CallPeek.Core;

/// <summary>
/// Minimal SIP message parser/serialiser — only the subset CallPeek needs.
/// Deliberately not a general purpose SIP stack.
/// </summary>
public sealed class SipMessage
{
    public bool IsRequest { get; init; }

    // Request line
    public string Method { get; init; } = "";
    public string RequestUri { get; init; } = "";

    // Status line
    public int StatusCode { get; init; }
    public string ReasonPhrase { get; init; } = "";

    public List<KeyValuePair<string, string>> Headers { get; } = new();
    public string Body { get; set; } = "";

    /// <summary>Compact header forms Asterisk may use, mapped to their long names.</summary>
    private static readonly Dictionary<string, string> CompactForms = new(StringComparer.OrdinalIgnoreCase)
    {
        ["i"] = "Call-ID",
        ["m"] = "Contact",
        ["f"] = "From",
        ["t"] = "To",
        ["v"] = "Via",
        ["c"] = "Content-Type",
        ["l"] = "Content-Length",
        ["s"] = "Subject",
        ["k"] = "Supported",
    };

    public static string Canonical(string name)
    {
        name = name.Trim();
        return CompactForms.TryGetValue(name, out var full) ? full : name;
    }

    public string? Get(string name)
    {
        name = Canonical(name);
        foreach (var h in Headers)
            if (string.Equals(h.Key, name, StringComparison.OrdinalIgnoreCase))
                return h.Value;
        return null;
    }

    public IEnumerable<string> GetAll(string name)
    {
        name = Canonical(name);
        foreach (var h in Headers)
            if (string.Equals(h.Key, name, StringComparison.OrdinalIgnoreCase))
                yield return h.Value;
    }

    public void Set(string name, string value)
    {
        name = Canonical(name);
        for (int i = 0; i < Headers.Count; i++)
        {
            if (string.Equals(Headers[i].Key, name, StringComparison.OrdinalIgnoreCase))
            {
                Headers[i] = new KeyValuePair<string, string>(name, value);
                return;
            }
        }
        Headers.Add(new KeyValuePair<string, string>(name, value));
    }

    public void Add(string name, string value) =>
        Headers.Add(new KeyValuePair<string, string>(Canonical(name), value));

    public static SipMessage? Parse(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;

        // Split headers from body on the first blank line.
        int split = raw.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        string head = split >= 0 ? raw[..split] : raw;
        string body = split >= 0 ? raw[(split + 4)..] : "";

        var lines = head.Split("\r\n", StringSplitOptions.None);
        if (lines.Length == 0) return null;

        var first = lines[0];
        SipMessage msg;

        if (first.StartsWith("SIP/2.0", StringComparison.OrdinalIgnoreCase))
        {
            var parts = first.Split(' ', 3);
            if (parts.Length < 2) return null;
            if (!int.TryParse(parts[1], out int code)) return null;
            msg = new SipMessage
            {
                IsRequest = false,
                StatusCode = code,
                ReasonPhrase = parts.Length > 2 ? parts[2] : "",
            };
        }
        else
        {
            var parts = first.Split(' ');
            if (parts.Length < 3) return null;
            msg = new SipMessage
            {
                IsRequest = true,
                Method = parts[0].ToUpperInvariant(),
                RequestUri = parts[1],
            };
        }

        // Unfold continuation lines (leading whitespace continues the previous header).
        string? pendingName = null;
        var pendingValue = new StringBuilder();

        void Flush()
        {
            if (pendingName is not null)
                msg.Headers.Add(new KeyValuePair<string, string>(
                    Canonical(pendingName), pendingValue.ToString().Trim()));
            pendingName = null;
            pendingValue.Clear();
        }

        for (int i = 1; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.Length == 0) continue;

            if (line[0] == ' ' || line[0] == '\t')
            {
                pendingValue.Append(' ').Append(line.Trim());
                continue;
            }

            Flush();

            int colon = line.IndexOf(':');
            if (colon <= 0) continue;
            pendingName = line[..colon];
            pendingValue.Append(line[(colon + 1)..].Trim());
        }
        Flush();

        msg.Body = body;
        return msg;
    }

    public string Serialise()
    {
        var sb = new StringBuilder();
        sb.Append(IsRequest
            ? $"{Method} {RequestUri} SIP/2.0\r\n"
            : $"SIP/2.0 {StatusCode} {ReasonPhrase}\r\n");

        foreach (var h in Headers)
            sb.Append(h.Key).Append(": ").Append(h.Value).Append("\r\n");

        // Content-Length is mandatory; always emit an accurate one.
        if (Get("Content-Length") is null)
            sb.Append("Content-Length: ").Append(Encoding.UTF8.GetByteCount(Body)).Append("\r\n");

        sb.Append("\r\n");
        if (Body.Length > 0) sb.Append(Body);
        return sb.ToString();
    }

    public override string ToString() => Serialise();
}
