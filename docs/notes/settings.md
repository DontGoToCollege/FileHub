# Settings

- **`Core\Settings\SettingsStore.cs` keeps settings.json.** Classes are in `AppSettings.cs`; callers use `AppSettings.Current.X.Y`. Saves are atomic, skipped when unchanged, made a second after a `SettingsBase` property changes, every 30 s for the rest, and at exit and sign-out. Daily copies of settings.json and tags.json are in `FileHub-Data\backups` (10 each); a damaged file is kept as `*.bad-<time>` and the newest good copy is used.
- **Add a setting:** a property with its default in the class it belongs to; use `Set(ref _field, value)` so it saves at once. A new class outside `SettingsBase` derives from `Extensible`, so a newer version's values survive. A property that may be null must default to null (nulls in the file are ignored).
- **Add a migration** (only to change what existing files hold): append one step to `SettingsMigrations.Steps`. Never reorder or remove one.
