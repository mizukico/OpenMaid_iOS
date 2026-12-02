# iOS folder picker bridge (`OpenMaidDocuments`)

The shell's Import panel needs a **folder** picker. Godot exposes no document-picker API, so this folder holds the
native bridge that provides one; the managed side is
`overlay/godot/shell/Ios/Shell/ImportPanel.cs`, which reaches it through `Engine.GetSingleton("OpenMaidDocuments")` and
falls back to a path text field when the singleton is absent (desktop runs, builds without the bridge).

**Status: reference implementation, not yet compiled or run on a device.** It is written against Godot 4.7's iOS plugin
ABI (`godot_plugin_init` / `godot_plugin_deinit` + `GODOT_PLUGIN_DECLARATION`, see `platform/ios/plugins` in the Godot
source tree). The build agent compiles it into the Xcode target; until then the C# side uses its fallback and the panel
says so on screen.

## Contract (what the shell expects)

| call | meaning |
|------|---------|
| `pick_folder()` | presents `UIDocumentPickerViewController` in **folder** mode (`UTTypeFolder`, `asCopy:NO`) |
| `last_picked_folder()` | `""` until the player picks; then the folder's file-system path |
| `release_access()` | called once the copy finished: drop the security-scoped access |

The C# side polls `last_picked_folder()` each frame while the picker is up, then starts the import on that path.

## Adding it to the build

1. Compile `OpenMaidDocuments.mm` (+ `.h`) against the Godot iOS headers (`godot/ios/plugin`, `godot/core`) into a static
   library, e.g. `libOpenMaidDocuments.ios.a` for `arm64` device and simulator.
2. Ship it as a Godot iOS plugin: a `.gdip` file plus `<plugin>/<build>/libOpenMaidDocuments.ios.a`, installed with
   `godot --headless --export` (the editor copies the plugin into the Xcode project) — or, if the build prefers,
   add the `.mm` to the generated Xcode target directly. Either way the two `extern "C"` entry points must be exported.
3. The `Info.plist` keys that make the picker and the app's own Documents folder useful:

   | key | value | why |
   |-----|-------|-----|
   | `UIFileSharingEnabled` | `true` | the app's `Documents` appears in the Files app ("On My iPhone / OpenMaid") |
   | `LSSupportsOpeningDocumentsInPlace` | `true` | the picked folder can be read in place instead of being copied by the system |
   | `UISupportsDocumentBrowser` | *(leave out)* | not a document browser app |

4. `UIBackgroundModes` is not needed: the copy runs while the app is foreground, and the panel shows progress; if iOS
   suspends the app mid-copy, the staging folder survives and the next attempt resumes at file granularity.

## What the shell does with the path

`GameImportPlanner.Plan` validates the folder with the same 38 checks the library uses, refuses when the destination
already exists, checks free space (data + 256 MiB), then `GameImporter.Run` copies into
`Documents/Games/.importing-<key>` on a worker and renames it to `Documents/Games/<key>` only after the copy passes the
same checks. An interrupted copy keeps its staging folder, so a retry copies only the files that are not complete yet.

## Security scope

The picked folder is outside the sandbox (iCloud Drive, "On My iPhone", another app's container). The delegate calls
`startAccessingSecurityScopedResource` and the shell calls `release_access` when the copy ends. A build that keeps the
`NSURL` should call `stopAccessingSecurityScopedResource` there; the reference keeps only the flag.
