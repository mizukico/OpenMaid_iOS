> **Status (2026-12-03): the in-app import panel is no longer shown.** The player copies a whole game package into
> `Documents/Games/` themselves — any folder name, including a wrapper folder — and the app resolves the game root by the
> `SYSTEM4.BIN` header up to two levels down. Extras (exe, dll, manual, patch backups) are ignored. The code below is kept
> as a library (the planner, the importer and its tests still run; the smoke drives it headlessly), but no screen offers it.

# The import library (kept, no longer on screen)

The app *can* import a game folder itself; that entry (`[Import] 导入游戏数据`, a folder picker plus a path field) was
removed from the first screen and from Settings when the product decision changed to "the player copies the whole package
in". What remains is the code: [`GameImportPlanner`/`GameImporter`](../platform/ios/Ome.Platform.Ios/GameLibrary/GameImporter.cs)
and the panel (`ImportPanel.cs`), which the headless smoke still exercises through `--import-source`.

## Where `Documents` comes from

The shell resolves its Documents directory once, at startup (`ShellPaths.DocumentsDirectory`, policy in
`DocumentsPathPolicy`): the `--documents=` override (headless runs), then Godot's `user://` — the sandbox Documents
folder on iOS — and only on a desktop host the platform's own answer. **On iOS the platform answer is never asked**:
`OS.GetSystemDir(Documents)` returns the app bundle (`…/org.openmaid.ome.app`), which under LiveContainer is writable, so
accepting it made the shell read and show the application folder (the v0.2.3 device bug). Any candidate inside an
`*.app` segment is refused, and the startup line names the choice:
`[shell] documents=<absolute path> source=override|user-data|fallback`.

## File names: matched without renaming anything

The player copies the package on a Windows machine, so a name can arrive as `data1.alf` instead of `DATA1.ALF`. iOS file
systems are case-sensitive, so a name typed by the port would simply fail there. The read layer therefore resolves names
in this order (`GameFileLookup`, platform layer):

1. **exact** — the name as the format writes it (`DATA1.ALF`, `$1$SC0000.BIN`); a correct install is untouched;
2. **unique case-insensitive match** — the directory listing is indexed by lowercase name, and the file is opened under
   the **real** name the listing reported, never the name we asked for;
3. **ambiguity** — two files that differ only by case (`DATA1.ALF` and `data1.alf`) are reported, not chosen; the message
   lists both real names.

Nothing is renamed, copied or modified: this is a read-side mapping. When the fallback was used, the library entry and
the status page say so (`提示：case-insensitive match used: data1.alf`). The validator, the library layout and the
resource provider all resolve through it; the tests use a **case-sensitive fake** file system (iOS semantics) so they
cannot pass on a Windows host for the wrong reason.

## Flow (of the library, as it stands)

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
