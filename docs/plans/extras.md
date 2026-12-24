# After the fast file work: what else to take from RustyFiles (2026-12-23)

Owner: "let's do everything except the other programs' open and save windows ... i do want that at some point but let's look at that after we do all these other ones that aren't as risky." RustyFiles is MIT: its code may be read and ported, with its copyright line beside any ported part. The safety net in `speed.md` holds for all of it: nothing is removed or replaced until the new one is proven good, and even then it goes to the Recycle Bin; doubt means it stays.

## Round 1 (0.3.242)
1. **Hard drives:** time E: and F: against Windows' engine; fix what's slower.
2. **Redo (Ctrl+Y):** does the last undone action again (copy, move, rename, delete to the bin, new folder or file, unzip). It runs the same function as the first time, so its questions and safety are the same. Any new action empties the redo list. A permanent delete is never redone.
3. **"Check every byte of plain copies too"** (Hub, Folder views; off by default): the read-back a move already does. A copy that fails it is listed and its bad file removed; the original is never touched.
4. **Paste text or a picture as a file:** paste in a folder with no files on the clipboard makes `Pasted text.txt` (UTF-8) or `Pasted picture.png`, selected with its name ready to type over. Never replaces. Undo sends it to the bin.
5. **Programs from the address bar:** `cmd`, `powershell`, `wt`, `code .` start in the open folder. A place (path, drive, `%VAR%`, `shell:`, or a name in the open folder) always wins. Looked up in App Paths and PATH only, never in the open folder, never as administrator, never from a completion.
6. **Compare the two panes' folders (Shift+F2):** marks what the other side lacks, has newer, older or of another size (2 s of slack for FAT); "Select what's different"; "Compare the contents too" on request. A folder on both sides counts as different when anything in it is. Sleeping drives are compared from the index; only comparing contents wakes one.
7. **Zip files:** make a .zip (or .7z with 7-Zip) from the right-click menu; add (drop, paste), rename, delete and new folder inside a .zip. A change writes a whole new zip beside the old one, checks it, sends the old one to the bin and takes its name; Undo brings the old one back. Other formats stay read-only. Left out: passwords.

## Round 2 (0.3.243)
8. **Quick preview on Space:** over the folder, arrows move on, Space or Esc closes; pictures, video and sound (the viewer's own parts), text, PDF, a zip's contents, else a details card. Two files selected: side by side.
9. **Convert (right-click):** pictures (JPEG, PNG, WebP, GIF), sound (MP3, FLAC, WAV, AAC) and video (MP4, sound only) with the library's FFmpeg, next to the original, never over it.

## Later, its own talk first
10. **Other programs' Open and Save windows in FileHub.** The riskiest: it reaches into other programs. Researched on 2026-12-23: [open-save.md](open-save.md), waiting for the owner's choice.

Skipped: FTP/SFTP, sending files between computers, 49 languages. Already here in FileHub's own form: duplicates, space map, colour tags, bulk rename, archives as folders.
