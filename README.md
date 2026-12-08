# CallPeek

A Windows tray app that shows **who is calling** on the office Asterisk PBX.
It cannot answer, hang up, dial, or carry audio — that is the point.

Windows counterpart to the baresip + GNOME Shell setup on mza
(see `~/Notes/Systems/MZA/baresip/README.md`).

---

## What it does

Registers with the PBX as an ordinary SIP extension so the PBX rings it as part of
the desk-phone ring group. When a call comes in it displays the caller, replies
`180 Ringing`, and **never** answers — the real phones keep ringing normally.

```
Asterisk 192.168.2.79
   |  SIP REGISTER (extension 22)
   |  SIP INVITE when the ring group fires
   v
CallPeek.exe  --> tray icon + balloon + on-screen banner
```

### Where the caller's *name* comes from

Not from CallPeek. Your dialplan sets it before the ring group is dialled:

```
; extensions.conf, [auto-attendant]
same => n,Set(CALLERID(name)=${DB(employees_cid/${CALLERID(num)})})      ; employees
same => n,Set(CALLERID(name)=${DB(known_callers_cid/${CALLERID(num)})})  ; known callers
```

Both run before `Goto(front-door,s,1)`, so the label arrives in the SIP `From`
display-name and any endpoint in the group sees it — baresip, MicroSIP or CallPeek.

**Caveat:** only the employee and known-caller branches set a name. An unknown
caller in business hours goes to the IVR; if they press 2 for the operator the ring
group is dialled with no name set, so CallPeek shows a bare number. That is the
dialplan's behaviour, not a CallPeek limitation.

---

## The safety invariant

CallPeek is a member of the ring group, so in principle it *could* steal a customer
call. It is built so that it cannot:

- The only responses it ever sends to an INVITE are **100 Trying**, **180 Ringing**
  and **487 Request Terminated**. There is no code path that emits a 2xx for an INVITE.
- There is **no audio, RTP, or codec code anywhere in the project** — and no NuGet
  dependencies at all, so nothing is pulled in transitively.
- This is enforced by a test (`src/CallPeek.Tests`) that drives a real INVITE at the
  watcher and asserts no 2xx with an INVITE CSeq is ever sent.

This is why CallPeek exists instead of a stripped-down MicroSIP: removing MicroSIP's
dial UI removes the *button*, not the *capability*. Here the capability is absent.

---

## Layout

| Path | What |
|---|---|
| `src/CallPeek.Core/` | SIP watcher. Platform-neutral, no dependencies, no UI. |
| `src/CallPeek.Tray/` | Windows tray app (WinForms). The only Windows-specific code. |
| `src/CallPeek.Probe/` | Console harness — run the SIP half on Linux against the real PBX. |
| `src/CallPeek.Tests/` | Self-contained checks, incl. a fake Asterisk. No test framework. |
| `build.sh` | Cross-builds `dist/win-x64/CallPeek.exe` from Linux. |

`CallPeek.Core` files:
- `SipMessage.cs` — minimal SIP parser/serialiser (header folding, compact forms)
- `DigestAuth.cs` — RFC 2617/7616 digest, MD5 + SHA-256, with/without `qop=auth`
- `SipWatcher.cs` — registration, re-registration, INVITE/CANCEL/OPTIONS handling
- `CallEvent.cs`, `WatcherConfig.cs`

---

## Building

Needs the .NET SDK (`pacman -S dotnet-sdk` — 10.0.111 was used here).

```bash
cd ~/Apps/callpeek
./build.sh                 # -> dist/win-x64/CallPeek.exe  (~50 MB)
```

Self-contained: the .NET runtime is bundled, so target PCs need **no** .NET install,
no admin rights, and no separate installer. `CallPeek.exe` is the only file.

The 50 MB is the bundled runtime. A framework-dependent build would be ~200 KB but
would require installing the .NET Desktop Runtime on every office PC — not worth it
for a handful of machines.

Run the tests (works on Linux):
```bash
dotnet run --project src/CallPeek.Tests/CallPeek.Tests.csproj
```

Test the SIP half against the real PBX from Linux:
```bash
dotnet run --project src/CallPeek.Probe/CallPeek.Probe.csproj -- /path/to/callpeek.json
```

---

## Deploying to a Windows PC

1. Copy `CallPeek.exe` to the PC (Downloads is fine) and run it.
2. Enter the extension and password, then click **Install**.
3. The settings window opens and shows **Connected as extension …**, or the reason it
   could not connect. The downloaded file can now be deleted.

The exe is not code-signed, so Windows SmartScreen may warn when a downloaded copy is
first run: *More info* → *Run anyway*.

Windows Firewall asks about CallPeek the first time it starts. Choose **Allow**; that is the
setting tested. Allowing needs an administrator account. The prompt does not come back
after an update or reinstall.

**Update:** run the newer `CallPeek.exe`; the button says **Update** and settings are kept.

**Replacing a hand-copied 1.0:** setup finds it through a running copy, a Startup shortcut or
its Windows Firewall rule, takes over its settings, and shows its folder with **Remove the old
version of CallPeek** ticked. It then deletes the old `CallPeek.exe`, `callpeek.json`,
`callpeek.example.json` and Startup shortcut, and the folder if it is named after CallPeek and
empty. Other files are never touched. Old firewall rules stay, because removing them needs an
administrator: Windows Defender Firewall → Inbound Rules.

**Uninstall:** Windows Settings → Apps → CallPeek.

What Install does, all for the current user only:

| What | Where |
|---|---|
| Program | `%LOCALAPPDATA%\Programs\CallPeek\CallPeek.exe` |
| Settings | `%LOCALAPPDATA%\CallPeek\callpeek.json` (the password is stored in plain text) |
| Start menu | `CallPeek` shortcut |
| Start at sign-in | `HKCU\…\CurrentVersion\Run`, value `CallPeek` |
| Apps list entry | `HKCU\…\CurrentVersion\Uninstall\CallPeek` |

To run without installing, pass a config file: `CallPeek.exe C:\path\callpeek.json`.

### Settings

Double-click the tray icon, right-click → **Settings…**, or open CallPeek from the Start
menu. **Save** reconnects straight away; no restart is needed.

- **Extension** must be unique per PC. Two PCs sharing one extension will fight over the
  registration and calls will show on only one of them.
- **Password** can be empty if the extension has none.
- **Renew login** (advanced) is raised automatically if the server requires a longer time; the
  NTT home gateway insists on 3600 seconds.
- **Local port** (advanced) only needs changing if another program uses 5062.

### Tray icon states

| Icon | Meaning |
|---|---|
| Grey outline | Connecting |
| Green outline | Registered, waiting |
| Solid amber | **Call ringing now** |
| Solid red | Registration failed — double-click to see why |

Logs: `%LOCALAPPDATA%\CallPeek\logs\` (7 days kept), or right-click → Open log folder.

---

## PBX side — NOT done by this project

CallPeek does not touch the PBX. For a PC to receive calls, on the Asterisk box:

1. Create the PJSIP endpoint/auth/aor for the extension (e.g. `22`).
2. **Add it to the ring group** — `/etc/asterisk/dynamic-deskphones.txt`, currently:
   ```
   PJSIP/20&PJSIP/70&PJSIP/77
   ```
   An extension that exists but is not in this file will register fine and show a
   green icon, but will never see a call. This is the most likely first-deploy
   confusion.
3. Reload: `asterisk -rx "pjsip reload"` (and `dialplan reload` if the file changed).

Note that file routes real customer calls — every extension added to it joins the
parallel `Dial()` for every inbound call.

---

## First deploy checklist

1. Create the extension on the PBX and add it to `dynamic-deskphones.txt`.
2. Optional, from Linux: run the Probe (see Building) and confirm `STATE: Registered`.
   This isolates SIP problems from Windows ones.
3. Run `CallPeek.exe` on the PC and install. Expect a green outline icon.
4. Place a test call. `9000`–`9009` in the dialplan are test extensions; `9006`
   forces the in-hours branch, `9005` simulates a known caller (i.e. one *with* a name).
