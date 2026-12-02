# 给 upstream 的补丁

本目录只放**给 upstream 的补丁**，不直接改 `upstream/` 子模块（子模块停在 pinned commit，`git submodule update`
不会丢东西）。补丁由 `bash tools/ios/apply_engine_patches.sh` 按序应用，`--revert` 回到干净上游。

已实测：每份补丁都在 pinned 上游（`8338af8`）的干净工作树上 `git apply` 通过；
应用后的引擎与游戏工程在 .NET 10.0.404 下编译通过（见 `platform/ios/README.md` 的验证命令）。

| 补丁 | 改什么 | 为什么 |
| --- | --- | --- |
| `0001-godot-main-ios-host.diff` | `godot/Main.cs`（2 处）、`Main.Exit.cs`（1 处） | iOS 从沙盒取 `--game-root`/`--data-root`；没有子进程也没有 launcher；生命周期通知转给平台层 |
| `0002-godot-diagnostics-hook.diff` | `godot/Main.cs`（`_Ready` 尾部 1 处） | 诊断采集的接线点：`IosDiagnosticsBootstrap.TryEnable(this)`（host 由平台层延迟注册，两边不需要顺序） |
| `0003-ownlibrary-no-libdl-on-ios.diff` | `OwnLibrary.cs` + 新增 `NativeImageLocation.cs` | iOS 没有 `libdl.so.2`；静态/内嵌形态下也没有独立库目录可找，不应进入 `dladdr` |
| `0004-ffmpeg-static-symbol-binding.diff` | `FfmpegMovieNative.cs` + 新增 `FfmpegLibraryBinding.cs` + 引擎 csproj | shim 链进 app 镜像后没有文件可开：`OME_IOS_STATIC_NATIVE` 下不装 `SetDllImportResolver`；文件名/候选顺序/RID 表抽成纯函数 |
| `0005-window-capabilities.diff` | `IWindowDevice.cs`、新增 `WindowDeviceCapabilities.cs`、`godot/Main.ScreenMode.cs` | 一块屏幕没有窗口：位置/尺寸/菜单条/系统菜单条按能力短路，而不是跑到桌面显示服务上 |
| `0006-ios-native-static-link.diff` | `godot/OME.csproj` | import 平台层两个 props（`OME_IOS_PLATFORM`、Host 文件、`DirectPInvoke` + 六个 `.a`） |

## 怎么应用

```bash
bash tools/ios/apply_engine_patches.sh            # 0001~0006，按序，幂等
bash tools/ios/apply_engine_patches.sh --revert   # 回到 pinned 上游
```

补丁依赖仓库布局：`upstream/`（子模块）与 `platform/ios/` 同级；`0006` 里的相对路径据此计算，
其他布局用 `-p:OmePlatformIosDir=<绝对路径>` 覆盖。

## 已知未覆盖（不在补丁里，属产品化）

- `Main.Screenshot.cs` 的桌面目录：iOS 上 `Environment.GetFolderPath(DesktopDirectory)` 返回空 → 截图功能自动禁用（不崩）。
- `Main.cs` 里 `C:/Windows/Fonts/...` 的探测只影响开发期日志输出。
- 触屏菜单/返回/设置等 UI：`0005` 只让窗口语义不再执行，替换 UI 由 `overlay/godot/` 提供。
