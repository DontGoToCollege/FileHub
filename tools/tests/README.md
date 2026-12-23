# Test scripts, kept for reuse

They only make throwaway files and clean up after themselves or are cleaned up after. Read one before running it: some still hold the folder names of the test they were written for.

| Scripts | What they do | Where |
|---|---|---|
| `guest.ps1` | helpers for the ones below (make files, hash them, find what's lost) | inside the test PC, in `C:\Test` |
| `stages.ps1`, `odd.ps1`, `full.ps1`, `held.ps1` | copy, move and replace: killed or cancelled at every stage, odd cases, a drive filling up, files in use | inside the test PC |
| `power.ps1`, `power-bin.ps1` (use `launch.ps1`) | switch the test PC off in the middle of a move or a delete | this PC, drives the test PC |
| `host.ps1`, `ui.ps1`, `gui-setup.ps1` | hands-on checks: read the test PC's screen as text and click what it names | `host.ps1` here, the others inside |
| `timing.ps1` | FileHub's engine against Windows' own | anywhere |
| `zip-kill.py`, `zip-*.sh`, `zip-t.ps1` | zip editing: killed or cancelled at every stage; `zip-env.sh` sets up the shell | this PC, a debug build |
| `redo-app.ps1`, `redo-self.ps1` | undo and redo in the running app, contents compared | this PC, background test mode |
| `compare-*.ps1` (`compare-lib.ps1` first) | paste as file, address bar programs, comparing folders | this PC, background test mode |

Test files go in the scratchpad or `<drive>:\Claude-Tests\<task>` and are deleted when the test is done; the scripts stay.
