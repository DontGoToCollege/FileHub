# Draft CHANGELOG entry for 0.3.254 (the releaser moves it into CHANGELOG.md)

## 0.3.254

Everything in FileHub now has a key, and you can change every one.

### Added
- **Key tips.** Tap Alt: a letter appears on every button; type it to press the button. (In FileHub windows a tap of Alt no longer opens the window menu.)
- **Menu letters.** Menu entries show a letter; the letter, or the action's own shortcut, runs the entry. Windows' own entries no longer underline letters of their own.
- **Left-hand keys.** The shortcuts on the right of the keyboard have a second key on the left. The old keys still work.
- **Win+Alt+Q** gives the keyboard to the strip under an Open or Save window, or to FileHub's taskbar; Esc gives it back. The space map works from the keyboard, and the tray icon's menu can be given a shortcut.
- **A new Shortcuts page** (Hub): shortcuts listed by where they work, search, "press a key to see what it does", second keys, and reset for one action or one place.

### Changed
- Where the viewer and the window share a key, the viewer wins.
- A held key acts once, except seeking, volume, stepping, zoom, frames, scrolling and the arrows. A held Win+E or Hub key opens one window.
- Numpad digits work like the digits on the top row.
- New and changed keys apply at once. Keys FileHub takes from other programs keep their Ctrl, Shift and Alt even when a window is busy, and only keys that do something where you are get taken (in a text box, all of FileHub's).
- Menus and tooltips show your keys.
- The Shortcuts page warns only about two actions on one key in the same place. **Reset all** now resets the sort keys too.

### Fixed
- In a text box, Alt+Z no longer undoes a file action.
- In Full window with a text box in use, Alt+Left now leaves Full window.
- While cropping a video, Space presses the crop bar's button instead of playing or pausing.
- A divider you have selected keeps the arrow keys.
- In the quick preview, F2 opens the rename box. A preview you have clicked takes Delete and F2, and its PDF's find and undo.
- The Checksums window's Close button and Esc work.
- In the Hub, AltGr no longer jumps to the search box.
