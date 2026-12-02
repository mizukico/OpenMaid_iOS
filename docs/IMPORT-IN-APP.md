# Importing the game data inside the app

The app can import a game folder itself; the user does not have to reach into LiveContainer's container from a computer.
The entry is on the boot page's guidance screen and on the Settings page, labelled **`[Import] 导入游戏数据`** (the
bracketed token is ASCII, so the button is readable even when no font can draw Chinese).

## Flow

1. **Pick a folder.** `[Import]` asks for the native bridge (`Engine.GetSingleton("OpenMaidDocuments")`, see
   `platform/ios/native/DocumentPicker/README.md`), which presents `UIDocumentPickerViewController` in folder mode.
   Without the bridge the panel falls back to a path field (`[Use path]`), and `[Files]` opens the Files app as a hint.
2. **Validate.** `GameImportPlanner.Plan` runs the same 38 checks the library uses (`GameDataValidator`). A failure
   shows `GameImportMessages`' sentence for the first failed check and copies nothing.
3. **Refuse an existing install.** If `Documents/Games/<key>` already exists the import stops with that sentence; the
   player deletes the old directory to re-import. Nothing is ever overwritten.
4. **Check space.** Required = data size + **256 MiB** margin; a shortfall is refused with both numbers ("共 X GiB；
   设备只剩 Y GiB").
5. **Copy.** `GameImporter.Run` copies into `Documents/Games/.importing-<key>` on a worker thread, reporting every
   1 MiB chunk: the panel shows the current file name, `n/N` files and GiB done.
6. **Verify, then rename.** The staged copy is validated with the same checks; only then is it renamed to
   `Documents/Games/<key>` — one rename inside the volume, so a library scan never sees a partial install.
7. **Refresh.** On success the panel calls back: the boot page rescans and moves to the game library, the Settings page
   refreshes.

## Interruption and retry

Cancelling (or iOS suspending the app, or an I/O error) leaves the staging folder in place and returns *Interrupted*;
`[Retry]` runs the same plan again and **skips files already complete** in the staging folder, so a 5 GiB copy that died
at 90% does not start over. A staging folder is never renamed unless the copy passes, so half a copy can never look
like an installed game.

## Where the code is

| part | file |
|------|------|
| decision (validate → target → space → plan) and the copy | `platform/ios/Ome.Platform.Ios/GameLibrary/GameImporter.cs` |
| the types and the file-system seam | `platform/ios/Ome.Platform.Ios/GameLibrary/GameImport.cs` |
| the real file operations (1 MiB chunks, read-only source) | `platform/ios/Ome.Platform.Ios/GameLibrary/PhysicalGameImportFileSystem.cs` |
| the UI (buttons, progress, cancel, retry) | `overlay/godot/shell/Ios/Shell/ImportPanel.cs` |
| the iOS folder picker bridge | `platform/ios/native/DocumentPicker/` |

## Tests

`platform/ios/Ome.Platform.Ios.Tests/Imports/GameImportTests.cs` (8 tests, fake file system): bad data is refused
before anything is copied, no space is refused with numbers, an interrupted copy keeps its staging folder and resumes,
a successful copy is renamed and leaves no staging, an existing install is refused and untouched, a nested folder is
refused, a copy that fails its own verification is not renamed, and the plan names the work and sizes the copy.

The headless smoke (`tools/shell/smoke-shell.py`, case D) also drives one real refusal through the boot page
(`--import-source=<a folder that is not game data>`) and asserts `[smoke] import=rejected`.
