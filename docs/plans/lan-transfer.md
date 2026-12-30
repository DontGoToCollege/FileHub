# Send files to other PCs and phones on the same network (researched 2026-12-30, nothing built)

Idea from [rustyfiles' Ferry](https://github.com/gelenmedya/rustyfiles/blob/main/docs/nearby-protocol.md). Skipped once
on 2026-12-23 (`extras.md`), picked up again, with phones. Not approved to build.

## What it is
FileHub sends and receives files on the local network: no server, account or internet.
**FileHub does all of it (owner, 2026-12-30): no other app.** PCs run FileHub; a phone installs nothing and uses its
browser on a page FileHub serves. (Looked at and dropped for this reason: the LocalSend app and its protocol.)

## Phones
- **Connect:** "Share with phone" (or right-click files, **Send to phone**) opens a window with a QR code. The phone's
  camera opens the page. No pairing, no PIN.
- **Phone to PC:** pick photos, videos or files on the page; they land in the save folder and show in the window.
- **PC to phone:** the page lists the files you chose, each with Download.
- **Access:** the QR code carries a random key. It works only while that window is open, so closing it ends access.

**Try on the real phone before building the rest (all Not verified):**
- The browser will warn about FileHub's self-made certificate; tap through. Do large downloads still work after that?
- An iPhone's picker may convert photos (HEIC to JPEG) or shrink videos. If so, originals still go by cable
  (`devices.md`, Import).
- Probably the page must stay on screen during a transfer. Folders can't be picked on a phone.

The warning is the price of encryption with nothing installed. Someone already on your network could fake the PC, and
the phone couldn't tell. Don't add a FileHub certificate authority to the phone to hide it: that key could sign any site.

## PC to PC
- **Send:** right-click files or folders, **Send to PC ▸ (name)**.
- **Receive:** a window shows who, how many files and how big, with Accept and Decline. No answer in 3 minutes is a
  decline.
- **Finding:** FileHub's own UDP multicast: name, id and port.
- **Pairing:** both show a six-digit code and both confirm. Each side commits to a random number before seeing the
  other's (commit, then reveal), and the code is made from both numbers and both certificates, so someone in the middle
  can't search for a matching code. After that both ends present their certificate and only the saved one is accepted.
- **Resume:** the receiver says how many bytes it holds of each file; a source whose size or date changed starts over.
  SHA-256 at the end.

**Settings** (Hub page "Nearby"): Receive from paired PCs (off by default), this PC's name, save folder (default
Downloads), paired PCs (with Remove), auto-accept (off by default).

## Safety (the risky size: separate review, builder does not release)
- Names and paths from the network: refuse `..`, absolute paths, drive letters, `:` streams and reserved names; never
  follow a link out of the save folder.
- Never overwrite (`name (2)`); write under a temporary name, rename when complete and checked.
- Mark received files as downloaded (`Zone.Identifier`); never open or run one.
- Check free space; cap request and header sizes, file count and simultaneous transfers.
- The phone page serves only the chosen files, never a path the phone names.
- Private networks only; listen only while Receive is on or the phone window is open.

## Build notes
- One small HTTPS server (HTTP/1.1 over `SslStream`) for both the phone page and the other PC. `HttpListener` needs
  administrator setup for HTTPS; Kestrel would make the exe bigger. `HttpClient` to send.
- No new package except one for the QR code (QRCoder, MIT). `UdpClient` and `CertificateRequest` are built in.
  TLS 1.2 on Windows 10. (Ferry's QUIC needs Windows 11 in .NET.)
- A new menu entry: read `hotkeys.md` first. New windows: `ScreenFit.Attach`.
- Tests stay on loopback in `--selftest` (refused paths, wrong or old key, pairing code on both ends, resume, bad
  hash). A `--test` run never announces itself on the network.
- Real checks need the owner's phone, and a second PC or Windows Sandbox.

## Stages
| Stage | What | Size |
|---|---|---|
| A | Phone page and QR window, both directions (trial on the phone first) | M |
| B | PCs: find, pair, send, receive, settings page | L |
| C | Resume, auto-accept | M |
| D | Later, if wanted: send clipboard, speed test | S each |

## Ask before building
- Save folder: Downloads, or a folder per sender?
- Should Receive work only while FileHub runs, or start it at sign-in?
