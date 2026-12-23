# Deleting and the Recycle Bin

- **Two engines.** `RecycleBin.Send` (bin) and `FastDelete.Run` (for good) are FileHub's own; `FileOperations.Delete` asks the questions around them. With the setting `Explorer.FastFileWork` off, or for a drive or one of Windows' own folders (`FastDelete.Guard`), Windows' engine does it with its own questions, as before.
- **Send never deletes for good.** One rename into `\$Recycle.Bin\<SID>` after writing the `$I` record; where that isn't surely right (`RecycleBin.Judge`, `OwnBin`), Windows' engine behind a guard; what the bin can't take comes back in Left, untouched. A full bin is a refusal too: Windows would drop the oldest items for good.
- **Windows' engine lies about recycling (seen 2026-12-23):** for an item bigger than the bin, `IFileOperation` with `FOFX_RECYCLEONDELETE` calls `PreDeleteItem` with `TSF_DELETE_RECYCLE_IF_POSSIBLE` set and then deletes it for good, silently. So the guard measures the item and the bin itself, with a tenth to spare. In a run that also holds an unrecyclable item, no item gets that flag: one run per item.
- Windows' plain `SHFileOperation` without `FOF_NOCONFIRMATION` does ask first there: that's what items in use or without rights are handed to.
- Explorer's Restore leaves the `$I` record behind, also its own. `RecycleBin.Held` skips records without an item.
- Records are flushed to the disk before the rename for up to 10 items at a time; more would take seconds on a busy disk.
- **Testing:** `FileHub.exe --test --filedelete <bin|permanent> <path>...` (temp folder only, set `TEMP` for another drive) writes `filedelete.txt` in the data folder. Never test with something big enough to push the owner's items out of the bin; a sparse file over the bin's limit takes no room and is refused.
