using CallPeek.Core;
using CallPeek.Tests;

// Self-contained checks for the platform-neutral half of CallPeek.
// No test framework dependency on purpose — `dotnet run` and read the output.

int passed = 0, failed = 0;

void Check(string name, bool condition, string? detail = null)
{
    if (condition)
    {
        Console.WriteLine($"  PASS  {name}");
        passed++;
    }
    else
    {
        Console.WriteLine($"  FAIL  {name}{(detail is null ? "" : $"  -- {detail}")}");
        failed++;
    }
}

Console.WriteLine("\n=== From-header parsing ===");
{
    var (n1, num1) = SipWatcher.ParseFrom("\"Hitachi Ltd\" <sip:0312345678@192.168.2.79>;tag=abc");
    Check("quoted display name", n1 == "Hitachi Ltd", $"got '{n1}'");
    Check("number from quoted", num1 == "0312345678", $"got '{num1}'");

    var (n2, num2) = SipWatcher.ParseFrom("<sip:0399998888@192.168.2.79>;tag=x");
    Check("no display name", n2 == "", $"got '{n2}'");
    Check("number without name", num2 == "0399998888", $"got '{num2}'");

    var (n3, num3) = SipWatcher.ParseFrom("Sales Dept <sip:201@192.168.2.79>");
    Check("unquoted display name", n3 == "Sales Dept", $"got '{n3}'");
    Check("internal extension", num3 == "201", $"got '{num3}'");

    var (_, num4) = SipWatcher.ParseFrom("<sip:anonymous@anonymous.invalid>;tag=y");
    Check("anonymous caller", num4 == "anonymous", $"got '{num4}'");

    // A Japanese label, as the known_callers AstDB would hold.
    var (n5, _) = SipWatcher.ParseFrom("\"株式会社テスト\" <sip:0312345678@192.168.2.79>");
    Check("utf-8 display name", n5 == "株式会社テスト", $"got '{n5}'");
}

Console.WriteLine("\n=== IncomingCall label formatting ===");
{
    Check("name + number",
        new IncomingCall { DisplayName = "Hitachi Ltd", Number = "0312345678" }.Label
        == "Hitachi Ltd (0312345678)");
    Check("number only",
        new IncomingCall { Number = "0312345678" }.Label == "0312345678");
    Check("name only",
        new IncomingCall { DisplayName = "Reception" }.Label == "Reception");
    Check("neither -> Unknown caller",
        new IncomingCall().Label == "Unknown caller");
    Check("name identical to number is not duplicated",
        new IncomingCall { DisplayName = "0312345678", Number = "0312345678" }.Label
        == "0312345678");
}

Console.WriteLine("\n=== SIP message round-trip ===");
{
    var raw = "INVITE sip:22@192.168.2.77:5062 SIP/2.0\r\n" +
              "Via: SIP/2.0/UDP 192.168.2.79:5060;branch=z9hG4bK1\r\n" +
              "From: \"Test\" <sip:555@192.168.2.79>;tag=a\r\n" +
              "To: <sip:22@192.168.2.79>\r\n" +
              "Call-ID: abc123\r\n" +
              "CSeq: 1 INVITE\r\n" +
              "Content-Length: 0\r\n\r\n";
    var parsed = SipMessage.Parse(raw);
    Check("parses request", parsed is { IsRequest: true, Method: "INVITE" });
    Check("reads Call-ID", parsed?.Get("Call-ID") == "abc123");
    Check("compact header maps to long form", SipMessage.Canonical("i") == "Call-ID");

    var multiVia = SipMessage.Parse(
        "SIP/2.0 200 OK\r\nVia: v1\r\nVia: v2\r\nCall-ID: z\r\n\r\n");
    Check("keeps repeated Via headers", multiVia!.GetAll("Via").Count() == 2);
}

Console.WriteLine("\n=== Live exchange against a fake Asterisk ===");
{
    const string ext = "22";
    const string pass = "pc1212";

    using var pbx = new FakePbx(ext, pass);
    pbx.Start();

    var cfg = new WatcherConfig
    {
        Server = "127.0.0.1",
        ServerPort = pbx.Port,
        Extension = ext,
        Password = pass,
        LocalPort = 0,
        RegisterExpirySeconds = 60,
    };

    var log = new List<string>();
    await using var watcher = new SipWatcher(cfg, l => { lock (log) log.Add(l); });

    IncomingCall? seenCall = null;
    string? endReason = null;
    watcher.CallStarted += (_, e) => seenCall = e.Call;
    watcher.CallEnded += (_, e) => endReason = e.Reason;

    await watcher.StartAsync();

    // Registration
    for (int i = 0; i < 50 && watcher.State != WatcherState.Registered; i++)
        await Task.Delay(100);

    Check("PBX challenged and got an authenticated REGISTER", pbx.RegisterAuthenticated);
    Check("digest response was correct", pbx.DigestWasCorrect);
    Check("watcher reached Registered", watcher.State == WatcherState.Registered,
        $"state={watcher.State}");

    // Incoming call
    const string callId = "testcall-001";
    await pbx.SendInviteAsync("Hitachi Ltd", "0312345678", callId);
    for (int i = 0; i < 40 && seenCall is null; i++) await Task.Delay(50);

    Check("CallStarted fired", seenCall is not null);
    Check("caller name extracted", seenCall?.DisplayName == "Hitachi Ltd",
        $"got '{seenCall?.DisplayName}'");
    Check("caller number extracted", seenCall?.Number == "0312345678",
        $"got '{seenCall?.Number}'");
    Check("label is what the tray will show", seenCall?.Label == "Hitachi Ltd (0312345678)");

    await Task.Delay(300);
    var afterInvite = pbx.Snapshot();
    var responses = afterInvite.Where(m => !m.IsRequest).ToList();

    Check("sent 100 Trying", responses.Any(r => r.StatusCode == 100));
    Check("sent 180 Ringing", responses.Any(r => r.StatusCode == 180));

    // ---- THE SAFETY INVARIANT ----
    var twoXX = responses.Where(r => r.StatusCode is >= 200 and < 300).ToList();
    var inviteCSeq2xx = twoXX.Where(r => (r.Get("CSeq") ?? "").Contains("INVITE")).ToList();
    Check("NEVER answered the INVITE (no 2xx with an INVITE CSeq)",
        inviteCSeq2xx.Count == 0,
        $"found {inviteCSeq2xx.Count}: {string.Join(", ", inviteCSeq2xx.Select(r => r.Get("CSeq")))}");

    // Retransmitted INVITE must not raise a second notification.
    int callsBefore = seenCall is null ? 0 : 1;
    seenCall = null;
    await pbx.SendInviteAsync("Hitachi Ltd", "0312345678", callId);
    await Task.Delay(300);
    Check("duplicate INVITE does not re-notify", seenCall is null && callsBefore == 1);

    // Cancel
    await pbx.SendCancelAsync(callId);
    for (int i = 0; i < 40 && endReason is null; i++) await Task.Delay(50);
    Check("CallEnded fired on CANCEL", endReason == "cancelled", $"got '{endReason}'");

    await Task.Delay(200);
    var all = pbx.Snapshot().Where(m => !m.IsRequest).ToList();
    Check("sent 487 Request Terminated",
        all.Any(r => r.StatusCode == 487));
    Check("487 carries the INVITE CSeq, not CANCEL",
        all.Any(r => r.StatusCode == 487 && (r.Get("CSeq") ?? "").Contains("INVITE")));

    // OPTIONS keepalive — without a 200 here Asterisk marks us Unavailable and stops ringing us.
    int before = pbx.Snapshot().Count(m => !m.IsRequest && m.StatusCode == 200);
    await pbx.SendOptionsAsync();
    await Task.Delay(400);
    int after = pbx.Snapshot().Count(m => !m.IsRequest && m.StatusCode == 200);
    Check("answers OPTIONS qualify with 200", after > before, $"{before} -> {after}");

    await watcher.StopAsync();
}

Console.WriteLine($"\n{passed} passed, {failed} failed\n");
return failed == 0 ? 0 : 1;
