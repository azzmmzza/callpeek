# Open items

Deferred work that is not critical. Delete an item once it is done.

## Avoid the Windows Firewall prompt on first start

**Now:** Windows asks about CallPeek the first time the installed copy starts. Choosing Allow
needs an administrator account. The prompt did not come back after an update or reinstall
(tested with 1.1.0 on Windows 11).

**Not known:** whether calls arrive without an Allow rule, for example after Cancel. The
20-second keep-alive in `SipWatcher` is meant to make that work, but it has only been tested
with the rule in place.

**To do:**
1. Remove the Allow rules for `%LOCALAPPDATA%\Programs\CallPeek\CallPeek.exe` on a test PC,
   start CallPeek, cancel the prompt, leave it idle for a few minutes, then place a call.
   Put the Allow rules back afterwards, and remove any Block rules that Cancel created.
2. Try to stop the prompt from appearing. Idea, untested: `SipWatcher.StartAsync` binds a fixed
   UDP port on all addresses, which is probably what triggers it. Connect the socket to the
   PBX without binding first, so that Windows picks the port.

**Watch out for:** with the second step the local port changes on every start. Extension 31
allows one contact on the PBX, so after a crash the old registration could block the new one
until it expires. Check `remove_existing` on the PBX first.

## Remove the firewall rules of 1.0

**Now:** setup removes a hand-copied 1.0 but leaves its inbound rules, because deleting them
needs an administrator. They do nothing unless another program is placed at the same path.

**To do:** decide whether a one-time administrator prompt during setup is worth it. If it is,
the same prompt could also add the Allow rule for the new version, which would replace the
firewall prompt above.

**By hand:** Windows Defender Firewall → Advanced settings → Inbound Rules → delete the
CallPeek rules whose program path is the old folder.
