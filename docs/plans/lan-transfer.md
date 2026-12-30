# Send files to other PCs and phones on the same network (researched 2026-12-30, nothing built)

Idea from [rustyfiles' Ferry](https://github.com/gelenmedya/rustyfiles/blob/main/docs/nearby-protocol.md). Skipped once
on 2026-12-23 (`extras.md`), picked up again, with phones. Not approved to build.

## What it is
FileHub sends and receives files on the local network: no server, account or internet. Phones use the free
[LocalSend](https://github.com/localsend/localsend) app (Apache-2.0; no phone code of ours).

**One network stack, not two:** FileHub speaks [LocalSend's protocol v2](https://github.com/localsend/protocol) to
everyone, and adds its own pairing and resume between two FileHubs. So a LocalSend app on a PC works too; rustyfiles
does not (QUIC, which .NET only has from Windows 11).

## Using it
- **Send:** right-click files or folders, **Send to PC or phone ▸ (name)**. A phone needs LocalSend open (**Not
  verified** for iOS in the background; assume it must be on screen).
- **Receive:** a window shows who, how many files and how big, with Accept and Decline. No answer in 3 minutes is a
  decline.
- **Settings:** a new Hub page, "Nearby": Receive, this PC's name, save folder (default Downloads), phone PIN, paired
  PCs (with Remove), auto-accept.

| Receive setting | Paired PCs | Phones and others |
|---|---|---|
| Off (default) | no | no |
| Paired PCs and PIN | yes | only with the PIN you set, then Accept |
| Everyone for 10 minutes | yes | yes, then Accept |

Auto-accept (off by default) is only ever for paired PCs: a LocalSend phone can't prove who it is.

## Protocol
- **Finding:** UDP multicast `224.0.0.167:53317`, fields `alias, version, deviceModel, deviceType, fingerprint, port,
  protocol, download, announce`; answers by `POST /api/localsend/v2/register` or UDP with `announce: false`. The TCP
  port is announced, so a LocalSend app on the same PC doesn't clash (share the UDP port).
- **Sending:** `POST prepare-upload` (`{info, files{id: id, fileName, size, fileType, sha256?}}`, `?pin=`) returns
  `{sessionId, files{id: token}}`; then `POST upload?sessionId&fileId&token` with the raw bytes; `POST cancel`.
  401 PIN, 403 declined, 409 busy, 429 too many tries.
- **Folders:** relative paths in `fileName`. **Not verified:** the spec gives no format; try it against the real app.
  Empty folders are not sent by LocalSend.
- **Encryption:** HTTPS with a certificate each device makes itself; its SHA-256 is the fingerprint. TLS 1.2 on
  Windows 10. **Not verified:** whether the current app asks the other side for a certificate.

## Between two FileHubs only
- **Pairing:** both show a six-digit code and both confirm. Each side commits to a random number before seeing the
  other's (commit, then reveal), and the code is made from both numbers and both certificates, so someone in the middle
  can't search for a matching code.
- After pairing both ends present their certificate, and only the saved one is accepted.
- **Resume:** the receiver says how many bytes it holds of each file; a source whose size or date changed starts over.
  The SHA-256 at the end is checked.

## Safety (the risky size: separate review, builder does not release)
- Paths from the network: refuse `..`, absolute paths, drive letters, `:` streams and reserved names; never follow a
  link out of the save folder.
- Never overwrite (`name (2)`); write under a temporary name, rename when complete and checked.
- Mark received files as downloaded (`Zone.Identifier`); never open or run one.
- Check free space before accepting; cap request and header sizes, file count and simultaneous offers.
- PIN: lock out after 3 wrong tries. Private networks only; listen only while FileHub runs and Receive is on.
- Sending to a new device: remember its certificate and warn if it changes.

## Build notes
- No new package: `UdpClient`, `SslStream`, `CertificateRequest`, `HttpClient` to send. To receive, a small HTTP/1.1
  reader over `SslStream` for these few routes (`HttpListener` needs administrator setup for HTTPS; Kestrel would make
  the exe bigger).
- A new menu entry: read `hotkeys.md` first. New window: `ScreenFit.Attach`.
- Tests stay on loopback in `--selftest` (refused paths, pairing code on both ends, PIN lockout, resume, bad hash). A
  `--test` run never announces itself on the network.
- A real check needs the owner's phone, and a second PC or Windows Sandbox.

## Stages
| Stage | What | Size |
|---|---|---|
| A | Find devices, receive from phones and LocalSend PCs, accept window, settings page | L |
| B | Send to ▸, progress, folders | M |
| C | FileHub pairing, auto-accept, resume | M |
| D | Later, if wanted: send clipboard, speed test | S each |

## Ask before building
- Is "only while FileHub runs" enough, or should Receive start at sign-in too?
- Save folder: Downloads, or a folder per sender?
