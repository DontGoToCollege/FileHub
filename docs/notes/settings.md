# Settings

- **`Core\Settings\SettingsStore.cs` keeps settings.json.** Classes are in `AppSettings.cs`; callers use `AppSettings.Current.X.Y`. Saves are atomic, skipped when unchanged, made a second after a `SettingsBase` property changes, every 30 s for the rest, and at exit and sign-out. Daily copies of settings.json and tags.json are in `FileHub-Data\backups` (10 each); a damaged file is kept as `*.bad-<time>` and the newest good copy is used.
- **Add a setting:** a property with its default in the class it belongs to; use `Set(ref _field, value)` so it saves at once. A new class outside `SettingsBase` derives from `Extensible`, so a newer version's values survive. A property that may be null must default to null (nulls in the file are ignored).
- **Add a migration** (only to change what existing files hold): append one step to `SettingsMigrations.Steps`. Never reorder or remove one.
- **Data folder moves (0.3.260):** `Paths.Repoint` rewrites paths under the old folder in settings.json and tags.json (values and keys) right after the move, before either is read. A new file that stores paths into the data folder joins its list. The daily backups keep the old paths.
- **Paths follow drive moves:** a new setting that holds a file or folder path goes in `Core\Settings\DriveMove.Apply` (a letter change, or parking under `::key\`); tags follow through `Tags.DriveMoved`.
