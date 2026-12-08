using System.Net;
using System.Net.Sockets;
using System.Text;

namespace CallPeek.Core;

/// <summary>
/// A SIP endpoint that registers with the PBX purely so the PBX will ring it,
/// reports who is calling, and NEVER answers.
///
/// SAFETY INVARIANT — this class must never send a 2xx final response to an INVITE.
/// Doing so would connect the call and steal it from the real desk phones. The only
/// responses we ever send to an INVITE are 100 Trying, 180 Ringing and 487 Request
/// Terminated. There is deliberately no audio/RTP code anywhere in this project, so
/// even an accidental answer could not carry media.
/// </summary>
public sealed class SipWatcher : IAsyncDisposable
{
    private readonly WatcherConfig _cfg;
    private readonly Action<string> _log;

    private UdpClient? _udp;
    private volatile IPEndPoint? _serverEndPoint;
    private IPAddress _localAddress = IPAddress.Loopback;
    private int _localPort;

    private CancellationTokenSource? _cts;
    private CancellationTokenSource? _registerCts;
    private Task? _receiveLoop;
    private Task? _registerLoop;
    private Task? _keepAliveLoop;

    // Completed by the receive loop with the PBX's verdict on the REGISTER in flight.
    private volatile TaskCompletionSource<bool>? _registerOutcome;
    private volatile bool _stopping;

    private readonly string _callIdRegister = NewToken();
    private readonly string _fromTagRegister = NewToken();
    private int _registerCSeq;
    private int _nonceCount;

    // Lifetime to ask for (raised if the PBX insists on more) and the one it last granted.
    private int _requestedExpiry;
    private int _grantedExpiry;

    // Call-IDs we are currently showing, so retransmitted INVITEs don't re-fire the UI.
    private readonly HashSet<string> _activeCalls = new(StringComparer.Ordinal);
    private readonly Lock _sync = new();

    public event EventHandler<CallStartedEventArgs>? CallStarted;
    public event EventHandler<CallEndedEventArgs>? CallEnded;
    public event EventHandler<StateChangedEventArgs>? StateChanged;

    public WatcherState State { get; private set; } = WatcherState.Stopped;

    /// <summary>How long to wait for the PBX to answer a REGISTER.</summary>
    public TimeSpan ResponseTimeout { get; init; } = TimeSpan.FromSeconds(8);

    /// <summary>Pause before trying again when the PBX could not be reached.</summary>
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>
    /// How often to send an empty keep-alive. Windows Firewall lets the PBX reach us only
    /// while it remembers our own outbound traffic, so regular packets avoid needing an
    /// inbound firewall rule, which would take administrator rights to add.
    /// </summary>
    public TimeSpan KeepAliveInterval { get; init; } = TimeSpan.FromSeconds(20);

    public SipWatcher(WatcherConfig cfg, Action<string>? log = null)
    {
        _cfg = cfg;
        _requestedExpiry = _grantedExpiry = cfg.RegisterExpirySeconds;
        _log = log ?? (_ => { });
    }

    private static string NewToken() => Guid.NewGuid().ToString("N")[..16];

    private void SetState(WatcherState state, string? detail = null)
    {
        State = state;
        _log($"state -> {state}{(detail is null ? "" : $" ({detail})")}");
        StateChanged?.Invoke(this, new StateChangedEventArgs(state, detail));
    }

    public Task StartAsync(CancellationToken outerToken = default)
    {
        _cfg.Validate();

        try
        {
            _udp = new UdpClient(new IPEndPoint(IPAddress.Any, _cfg.LocalPort));
        }
        catch (SocketException ex) when (
            ex.SocketErrorCode is SocketError.AddressAlreadyInUse or SocketError.AccessDenied)
        {
            throw new InvalidOperationException(
                $"Local port {_cfg.LocalPort} is in use by another program. Choose a different local port.", ex);
        }
        _localPort = ((IPEndPoint)_udp.Client.LocalEndPoint!).Port;

        _cts = CancellationTokenSource.CreateLinkedTokenSource(outerToken);
        _registerCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        _receiveLoop = Task.Run(() => ReceiveLoopAsync(_cts.Token));
        _registerLoop = Task.Run(() => RegisterLoopAsync(_registerCts.Token));
        _keepAliveLoop = Task.Run(() => KeepAliveLoopAsync(_cts.Token));
        return Task.CompletedTask;
    }

    /// <summary>
    /// Runs before every registration rather than once at start: at login the network is
    /// often not up yet, and a laptop can change address while we are running.
    /// </summary>
    private async Task ResolveAddressesAsync(CancellationToken token)
    {
        var addresses = await Dns.GetHostAddressesAsync(_cfg.Server, token);
        var serverIp = Array.Find(addresses, a => a.AddressFamily == AddressFamily.InterNetwork)
                       ?? throw new InvalidOperationException($"No IPv4 address for {_cfg.Server}");
        var local = DetermineLocalAddress(serverIp);

        if (!local.Equals(_localAddress) || !serverIp.Equals(_serverEndPoint?.Address))
            _log($"using {local}:{_localPort}, PBX {serverIp}:{_cfg.ServerPort}");

        _localAddress = local;
        _serverEndPoint = new IPEndPoint(serverIp, _cfg.ServerPort);
    }

    /// <summary>Finds which local interface address the PBX would see us on.</summary>
    private static IPAddress DetermineLocalAddress(IPAddress serverIp)
    {
        try
        {
            using var probe = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            probe.Connect(serverIp, 5060);
            if (probe.LocalEndPoint is IPEndPoint ep) return ep.Address;
        }
        catch (SocketException)
        {
            // Fall through to the loopback default below.
        }
        return IPAddress.Loopback;
    }

    // ---------------------------------------------------------------- registration

    private async Task RegisterLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                // A routine refresh stays "Registered" unless it actually fails.
                if (State != WatcherState.Registered) SetState(WatcherState.Registering);

                await ResolveAddressesAsync(token);

                var outcome = NewOutcome();
                _nonceCount = 0;
                await SendRegisterAsync(null, token);

                try
                {
                    await outcome.Task.WaitAsync(ResponseTimeout, token);
                }
                catch (TimeoutException)
                {
                    throw new TimeoutException(
                        $"No answer from the PBX at {_cfg.Server}:{_cfg.ServerPort}");
                }

                // Re-register a little before the PBX would expire us. A rejection waits just
                // as long: hammering with bad credentials could get this PC banned.
                int waitSeconds = Math.Max(_grantedExpiry - 30, Math.Max(15, _grantedExpiry / 2));
                await Task.Delay(TimeSpan.FromSeconds(waitSeconds), token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                SetState(WatcherState.RegistrationFailed, ex.Message);
                try { await Task.Delay(RetryDelay, token); }
                catch (OperationCanceledException) { return; }
            }
        }
    }

    private TaskCompletionSource<bool> NewOutcome() =>
        _registerOutcome = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

    private async Task KeepAliveLoopAsync(CancellationToken token)
    {
        var packet = "\r\n\r\n"u8.ToArray();
        while (!token.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(KeepAliveInterval, token);
                if (_udp is { } udp && _serverEndPoint is { } server)
                    await udp.SendAsync(packet, server, token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                _log($"keep-alive failed: {ex.Message}");
            }
        }
    }

    private async Task SendRegisterAsync(string? authorization, CancellationToken token)
    {
        _registerCSeq++;

        string aor = $"sip:{_cfg.Extension}@{_cfg.Server}";
        var msg = new SipMessage
        {
            IsRequest = true,
            Method = "REGISTER",
            RequestUri = $"sip:{_cfg.Server}",
        };

        msg.Add("Via", $"SIP/2.0/UDP {_localAddress}:{_localPort};branch=z9hG4bK{NewToken()};rport");
        msg.Add("Max-Forwards", "70");
        msg.Add("From", $"<{aor}>;tag={_fromTagRegister}");
        msg.Add("To", $"<{aor}>");
        msg.Add("Call-ID", _callIdRegister);
        msg.Add("CSeq", $"{_registerCSeq} REGISTER");
        msg.Add("Contact", $"<sip:{_cfg.Extension}@{_localAddress}:{_localPort}>");
        // Expires 0 means de-register.
        msg.Add("Expires", (_stopping ? 0 : _requestedExpiry).ToString());
        msg.Add("User-Agent", "CallPeek/1.0");
        if (authorization is not null) msg.Add("Authorization", authorization);
        msg.Add("Content-Length", "0");

        await SendAsync(msg, token);
    }

    private async Task HandleRegisterResponseAsync(SipMessage response, CancellationToken token)
    {
        switch (response.StatusCode)
        {
            case 200:
                _nonceCount = 0;
                if (!_stopping)
                {
                    _grantedExpiry = ParseGrantedExpiry(response) ?? _requestedExpiry;
                    SetState(WatcherState.Registered);
                }
                _registerOutcome?.TrySetResult(true);
                break;

            case 401:
            case 407:
            {
                var headerName = response.StatusCode == 401 ? "WWW-Authenticate" : "Proxy-Authenticate";
                var header = response.Get(headerName);
                if (header is null)
                {
                    RegistrationRejected($"{response.StatusCode} without {headerName}");
                    return;
                }

                if (_cfg.Password.Length == 0)
                {
                    RegistrationRejected($"The PBX asks for a password for extension {_cfg.Extension}");
                    return;
                }

                // Guard against an auth loop if the PBX keeps rejecting our credentials.
                if (_nonceCount >= 3)
                {
                    RegistrationRejected("Wrong extension or password");
                    _nonceCount = 0;
                    return;
                }

                _nonceCount++;
                var challenge = DigestAuth.ParseChallenge(header);
                var auth = DigestAuth.BuildResponse(
                    challenge, _cfg.Extension, _cfg.Password,
                    "REGISTER", $"sip:{_cfg.Server}", _nonceCount);

                await SendRegisterAsync(auth, token);
                break;
            }

            case 423 when !_stopping
                          && int.TryParse(response.Get("Min-Expires"), out int minimum)
                          && minimum > _requestedExpiry && minimum <= 86400:
                // Interval Too Brief: ask again with the shortest lifetime it accepts.
                _log($"PBX requires a registration of at least {minimum}s");
                _requestedExpiry = minimum;
                await SendRegisterAsync(null, token);
                break;

            case 403:
                RegistrationRejected("Wrong extension or password (403)");
                break;

            case 404:
                RegistrationRejected($"Extension {_cfg.Extension} does not exist on the PBX (404)");
                break;

            default:
                if (response.StatusCode >= 400)
                    RegistrationRejected($"{response.StatusCode} {response.ReasonPhrase}");
                break;
        }
    }

    /// <summary>The registrar may grant a different lifetime than we asked for.</summary>
    private int? ParseGrantedExpiry(SipMessage response)
    {
        // Our own binding if several are listed, recognised by the port we bound.
        foreach (var contact in response.GetAll("Contact").SelectMany(c => c.Split(',')))
        {
            if (!contact.Contains($"{_localAddress}:{_localPort}", StringComparison.Ordinal)) continue;
            foreach (var parameter in contact.Split(';').Skip(1))
            {
                var pair = parameter.Split('=', 2, StringSplitOptions.TrimEntries);
                if (pair.Length == 2 && pair[0].Equals("expires", StringComparison.OrdinalIgnoreCase)
                    && int.TryParse(pair[1].Trim('"'), out int seconds) && seconds > 0)
                    return seconds;
            }
        }
        return int.TryParse(response.Get("Expires"), out int header) && header > 0 ? header : null;
    }

    private void RegistrationRejected(string reason)
    {
        if (!_stopping) SetState(WatcherState.RegistrationFailed, reason);
        _registerOutcome?.TrySetResult(false);
    }

    // ---------------------------------------------------------------- receive

    private async Task ReceiveLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                var result = await _udp!.ReceiveAsync(token);
                var raw = Encoding.UTF8.GetString(result.Buffer);
                var msg = SipMessage.Parse(raw);
                if (msg is null) continue;

                _log($"<- {(msg.IsRequest ? $"{msg.Method} {msg.RequestUri}" : $"{msg.StatusCode} {msg.ReasonPhrase}")}");

                if (msg.IsRequest) await HandleRequestAsync(msg, result.RemoteEndPoint, token);
                else await HandleResponseAsync(msg, token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                _log($"receive error: {ex.Message}");
            }
        }
    }

    private async Task HandleResponseAsync(SipMessage msg, CancellationToken token)
    {
        var cseq = msg.Get("CSeq") ?? "";
        if (cseq.Contains("REGISTER", StringComparison.OrdinalIgnoreCase))
            await HandleRegisterResponseAsync(msg, token);
    }

    private async Task HandleRequestAsync(SipMessage msg, IPEndPoint from, CancellationToken token)
    {
        switch (msg.Method)
        {
            case "INVITE":
                await HandleInviteAsync(msg, token);
                break;

            case "CANCEL":
                // 200 to the CANCEL itself, then 487 to kill the INVITE transaction.
                await SendResponseAsync(msg, 200, "OK", token);
                await SendResponseAsync(msg, 487, "Request Terminated", token, asInviteResponse: true);
                EndCall(msg.Get("Call-ID") ?? "", "cancelled");
                break;

            case "BYE":
                // We never answer, so a BYE is unexpected — acknowledge it and clear anyway.
                await SendResponseAsync(msg, 200, "OK", token);
                EndCall(msg.Get("Call-ID") ?? "", "ended");
                break;

            case "ACK":
                // Acknowledges our 487. Nothing to send.
                break;

            case "OPTIONS":
                // Asterisk qualifies endpoints with OPTIONS; failing to answer marks us
                // Unavailable and the PBX stops ringing us entirely.
                await SendResponseAsync(msg, 200, "OK", token);
                break;

            default:
                await SendResponseAsync(msg, 405, "Method Not Allowed", token);
                break;
        }
    }

    private async Task HandleInviteAsync(SipMessage msg, CancellationToken token)
    {
        string callId = msg.Get("Call-ID") ?? NewToken();

        // Always acknowledge, even for a retransmission, so the PBX stops resending.
        await SendResponseAsync(msg, 100, "Trying", token, asInviteResponse: true);
        await SendResponseAsync(msg, 180, "Ringing", token, asInviteResponse: true);

        bool isNew;
        lock (_sync) isNew = _activeCalls.Add(callId);
        if (!isNew) return;

        var (name, number) = ParseFrom(msg.Get("From") ?? "");
        var call = new IncomingCall
        {
            DisplayName = name,
            Number = number,
            CallId = callId,
        };

        _log($"INCOMING {call.Label} [{callId}]");
        CallStarted?.Invoke(this, new CallStartedEventArgs(call));
    }

    private void EndCall(string callId, string reason)
    {
        bool existed;
        lock (_sync) existed = _activeCalls.Remove(callId);
        if (!existed) return;

        _log($"ENDED [{callId}] {reason}");
        CallEnded?.Invoke(this, new CallEndedEventArgs(callId, reason));
    }

    /// <summary>
    /// Pulls the display name and user part out of a From header, e.g.
    /// "Hitachi Ltd" &lt;sip:0312345678@192.168.2.79&gt;;tag=abc
    /// </summary>
    public static (string Name, string Number) ParseFrom(string header)
    {
        if (string.IsNullOrWhiteSpace(header)) return ("", "");

        string name = "";
        string work = header.Trim();

        // Quoted display name.
        if (work.StartsWith('"'))
        {
            int closing = work.IndexOf('"', 1);
            if (closing > 0)
            {
                name = work[1..closing];
                work = work[(closing + 1)..].Trim();
            }
        }
        else
        {
            // Unquoted display name, everything before '<'.
            int lt = work.IndexOf('<');
            if (lt > 0)
            {
                name = work[..lt].Trim();
                work = work[lt..];
            }
        }

        // URI, between < > if present.
        string uri = work;
        int open = work.IndexOf('<');
        int close = work.IndexOf('>');
        if (open >= 0 && close > open) uri = work[(open + 1)..close];

        // Strip scheme, then take the user part before '@'.
        foreach (var scheme in new[] { "sip:", "sips:", "tel:" })
        {
            if (uri.StartsWith(scheme, StringComparison.OrdinalIgnoreCase))
            {
                uri = uri[scheme.Length..];
                break;
            }
        }

        int at = uri.IndexOf('@');
        string number = at >= 0 ? uri[..at] : uri;

        // Drop any URI parameters hanging off the user part.
        int semi = number.IndexOf(';');
        if (semi >= 0) number = number[..semi];

        return (name.Trim(), number.Trim());
    }

    // ---------------------------------------------------------------- send

    private async Task SendResponseAsync(
        SipMessage request, int code, string reason, CancellationToken token, bool asInviteResponse = false)
    {
        var response = new SipMessage
        {
            IsRequest = false,
            StatusCode = code,
            ReasonPhrase = reason,
        };

        // Via headers are echoed back in order — they route the response home.
        foreach (var via in request.GetAll("Via")) response.Add("Via", via);

        response.Add("From", request.Get("From") ?? "");

        // A final/provisional response needs a To tag so the dialog is identifiable.
        var to = request.Get("To") ?? "";
        if (!to.Contains(";tag=", StringComparison.OrdinalIgnoreCase) && code > 100)
            to += $";tag={NewToken()}";
        response.Add("To", to);

        response.Add("Call-ID", request.Get("Call-ID") ?? "");

        // 487 answers the INVITE transaction, so it must carry the INVITE's CSeq.
        response.Add("CSeq", asInviteResponse && request.Method == "CANCEL"
            ? (request.Get("CSeq") ?? "").Replace("CANCEL", "INVITE", StringComparison.OrdinalIgnoreCase)
            : request.Get("CSeq") ?? "");

        if (code == 180 || code == 100)
            response.Add("Contact", $"<sip:{_cfg.Extension}@{_localAddress}:{_localPort}>");

        response.Add("User-Agent", "CallPeek/1.0");
        response.Add("Content-Length", "0");

        await SendAsync(response, token);
    }

    private async Task SendAsync(SipMessage msg, CancellationToken token)
    {
        if (_udp is null || _serverEndPoint is null) return;
        var bytes = Encoding.UTF8.GetBytes(msg.Serialise());
        await _udp.SendAsync(bytes, bytes.Length, _serverEndPoint);
        _log($"-> {(msg.IsRequest ? msg.Method : $"{msg.StatusCode} {msg.ReasonPhrase}")}");
    }

    // ---------------------------------------------------------------- shutdown

    public async Task StopAsync()
    {
        if (_cts is null) return;

        _stopping = true;
        try
        {
            // Politely de-register so the PBX stops ringing this PC immediately. The PBX
            // challenges this too, so keep receiving until it confirms.
            await _registerCts!.CancelAsync();
            if (_registerLoop is not null) await _registerLoop.WaitAsync(TimeSpan.FromSeconds(1));

            if (State == WatcherState.Registered)
            {
                var outcome = NewOutcome();
                _nonceCount = 0;
                await SendRegisterAsync(null, _cts.Token);
                await outcome.Task.WaitAsync(TimeSpan.FromSeconds(1));
            }
        }
        catch
        {
            // Best effort only — we are shutting down regardless.
        }

        await _cts.CancelAsync();

        try
        {
            if (_receiveLoop is not null && _keepAliveLoop is not null)
                await Task.WhenAll(_receiveLoop, _keepAliveLoop).WaitAsync(TimeSpan.FromSeconds(3));
        }
        catch
        {
            // Loops are cancelled; ignore whatever they threw on the way out.
        }

        _udp?.Dispose();
        _udp = null;
        _registerCts?.Dispose();
        _cts.Dispose();
        _cts = null;
        SetState(WatcherState.Stopped);
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
    }
}
