using System.Net;
using System.Net.Sockets;
using System.Text;
using CallPeek.Core;

namespace CallPeek.Tests;

/// <summary>
/// Stands in for Asterisk: challenges the REGISTER, verifies the digest exactly as
/// Asterisk would, then drives INVITE / CANCEL / OPTIONS at the watcher and records
/// every response it sends back.
/// </summary>
public sealed class FakePbx : IDisposable
{
    private readonly UdpClient _udp;
    private readonly string _expectedUser;
    private readonly string _expectedPassword;
    private readonly CancellationTokenSource _cts = new();

    public int Port { get; }
    public IPEndPoint? WatcherEndPoint { get; private set; }

    public List<SipMessage> Received { get; } = new();
    private readonly Lock _sync = new();

    /// <summary>False accepts any REGISTER without a challenge, like an extension with no password.</summary>
    public bool RequireAuth { get; init; } = true;

    /// <summary>Shorter registrations are refused with 423, as the NTT home gateway does.</summary>
    public int MinExpires { get; init; }

    public bool RegisterAuthenticated { get; private set; }
    public bool DigestWasCorrect { get; private set; }

    public string Realm { get; } = "asterisk";
    public string Nonce { get; } = Guid.NewGuid().ToString("N");

    public FakePbx(string user, string password, int port = 0)
    {
        _expectedUser = user;
        _expectedPassword = password;
        _udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, port));
        Port = ((IPEndPoint)_udp.Client.LocalEndPoint!).Port;
    }

    public void Start() => _ = Task.Run(LoopAsync);

    private async Task LoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                var res = await _udp.ReceiveAsync(_cts.Token);
                var msg = SipMessage.Parse(Encoding.UTF8.GetString(res.Buffer));
                if (msg is null) continue;

                WatcherEndPoint = res.RemoteEndPoint;
                lock (_sync) Received.Add(msg);

                if (msg.IsRequest && msg.Method == "REGISTER")
                    await HandleRegisterAsync(msg, res.RemoteEndPoint);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception) { /* test harness: keep going */ }
        }
    }

    private async Task HandleRegisterAsync(SipMessage reg, IPEndPoint from)
    {
        int expires = int.Parse(reg.Get("Expires") ?? "0");
        if (expires > 0 && expires < MinExpires)
        {
            var tooBrief = new SipMessage { IsRequest = false, StatusCode = 423, ReasonPhrase = "Interval Too Brief" };
            CopyDialog(reg, tooBrief);
            tooBrief.Add("Min-Expires", MinExpires.ToString());
            tooBrief.Add("Content-Length", "0");
            await SendAsync(tooBrief, from);
            return;
        }

        if (!RequireAuth)
        {
            var accepted = new SipMessage { IsRequest = false, StatusCode = 200, ReasonPhrase = "OK" };
            CopyDialog(reg, accepted);
            accepted.Add("Content-Length", "0");
            await SendAsync(accepted, from);
            return;
        }

        var auth = reg.Get("Authorization");

        if (auth is null)
        {
            // First REGISTER: challenge it, exactly as Asterisk does.
            var challenge = new SipMessage
            {
                IsRequest = false, StatusCode = 401, ReasonPhrase = "Unauthorized",
            };
            CopyDialog(reg, challenge);
            challenge.Add("WWW-Authenticate",
                $"Digest realm=\"{Realm}\", nonce=\"{Nonce}\", algorithm=MD5, qop=\"auth\"");
            challenge.Add("Content-Length", "0");
            await SendAsync(challenge, from);
            return;
        }

        // Second REGISTER: verify the digest the way Asterisk would.
        var p = DigestAuth.ParseChallenge(auth);
        p.TryGetValue("response", out var given);
        p.TryGetValue("uri", out var uri);
        p.TryGetValue("nc", out var nc);
        p.TryGetValue("cnonce", out var cnonce);
        p.TryGetValue("qop", out var qop);

        string ha1 = Md5($"{_expectedUser}:{Realm}:{_expectedPassword}");
        string ha2 = Md5($"REGISTER:{uri}");
        string expected = string.IsNullOrEmpty(qop)
            ? Md5($"{ha1}:{Nonce}:{ha2}")
            : Md5($"{ha1}:{Nonce}:{nc}:{cnonce}:{qop}:{ha2}");

        DigestWasCorrect = string.Equals(given, expected, StringComparison.OrdinalIgnoreCase);
        RegisterAuthenticated = true;

        var ok = new SipMessage
        {
            IsRequest = false,
            StatusCode = DigestWasCorrect ? 200 : 403,
            ReasonPhrase = DigestWasCorrect ? "OK" : "Forbidden",
        };
        CopyDialog(reg, ok);
        ok.Add("Content-Length", "0");
        await SendAsync(ok, from);
    }

    private static string Md5(string s)
    {
        var bytes = System.Security.Cryptography.MD5.HashData(Encoding.UTF8.GetBytes(s));
        var sb = new StringBuilder();
        foreach (var b in bytes) sb.Append(b.ToString("x2"));
        return sb.ToString();
    }

    private static void CopyDialog(SipMessage from, SipMessage to)
    {
        foreach (var v in from.GetAll("Via")) to.Add("Via", v);
        to.Add("From", from.Get("From") ?? "");
        to.Add("To", (from.Get("To") ?? "") + ";tag=pbxtag");
        to.Add("Call-ID", from.Get("Call-ID") ?? "");
        to.Add("CSeq", from.Get("CSeq") ?? "");
    }

    /// <summary>Sends an INVITE at the watcher, as the ring group would.</summary>
    public async Task SendInviteAsync(string displayName, string number, string callId)
    {
        var target = WatcherEndPoint ?? throw new InvalidOperationException("watcher endpoint unknown");

        var invite = new SipMessage
        {
            IsRequest = true,
            Method = "INVITE",
            RequestUri = $"sip:{_expectedUser}@{target.Address}:{target.Port}",
        };
        invite.Add("Via", $"SIP/2.0/UDP 127.0.0.1:{Port};branch=z9hG4bK{Guid.NewGuid():N}");
        invite.Add("Max-Forwards", "70");
        invite.Add("From", $"\"{displayName}\" <sip:{number}@127.0.0.1>;tag=pbxcaller");
        invite.Add("To", $"<sip:{_expectedUser}@127.0.0.1>");
        invite.Add("Call-ID", callId);
        invite.Add("CSeq", "1 INVITE");
        invite.Add("Contact", $"<sip:127.0.0.1:{Port}>");
        invite.Add("Content-Type", "application/sdp");
        invite.Body =
            "v=0\r\no=- 1 1 IN IP4 127.0.0.1\r\ns=-\r\nc=IN IP4 127.0.0.1\r\n" +
            "t=0 0\r\nm=audio 40000 RTP/AVP 0 8\r\na=rtpmap:0 PCMU/8000\r\n";

        await SendAsync(invite, target);
    }

    public async Task SendCancelAsync(string callId)
    {
        var target = WatcherEndPoint!;
        var cancel = new SipMessage
        {
            IsRequest = true,
            Method = "CANCEL",
            RequestUri = $"sip:{_expectedUser}@{target.Address}:{target.Port}",
        };
        cancel.Add("Via", $"SIP/2.0/UDP 127.0.0.1:{Port};branch=z9hG4bK{Guid.NewGuid():N}");
        cancel.Add("From", "\"x\" <sip:x@127.0.0.1>;tag=pbxcaller");
        cancel.Add("To", $"<sip:{_expectedUser}@127.0.0.1>");
        cancel.Add("Call-ID", callId);
        cancel.Add("CSeq", "1 CANCEL");
        cancel.Add("Content-Length", "0");
        await SendAsync(cancel, target);
    }

    public async Task SendOptionsAsync()
    {
        var target = WatcherEndPoint!;
        var opt = new SipMessage
        {
            IsRequest = true,
            Method = "OPTIONS",
            RequestUri = $"sip:{_expectedUser}@{target.Address}:{target.Port}",
        };
        opt.Add("Via", $"SIP/2.0/UDP 127.0.0.1:{Port};branch=z9hG4bK{Guid.NewGuid():N}");
        opt.Add("From", $"<sip:asterisk@127.0.0.1>;tag=qualify");
        opt.Add("To", $"<sip:{_expectedUser}@127.0.0.1>");
        opt.Add("Call-ID", Guid.NewGuid().ToString("N"));
        opt.Add("CSeq", "1 OPTIONS");
        opt.Add("Content-Length", "0");
        await SendAsync(opt, target);
    }

    private async Task SendAsync(SipMessage msg, IPEndPoint to)
    {
        var bytes = Encoding.UTF8.GetBytes(msg.Serialise());
        await _udp.SendAsync(bytes, bytes.Length, to);
    }

    public List<SipMessage> Snapshot()
    {
        lock (_sync) return new List<SipMessage>(Received);
    }

    public void Dispose()
    {
        _cts.Cancel();
        _udp.Dispose();
        _cts.Dispose();
    }
}
