# `platform/ios/`：iOS 平台层与引擎接入

这里放三类东西：**平台层程序集**（纯 BCL，可在开发机跑单测）、**Godot 宿主胶水**（编进游戏程序集），以及
**引擎接入的构建侧契约**（`.props` 与补丁说明）。iOS 三处硬阻断点的落点都在这一层，改动本身以
`patches/ios/` 的形式叠加在上游子模块上，本目录不含上游源码副本。

## 文件

| 文件 | 作用 |
| --- | --- |
| `Ome.Platform.Ios/` | 平台层：沙盒/路径/日志/生命周期/诊断包/AOT 身份。不依赖引擎与 Godot，`Ome.Platform.Ios.Tests` 直接测它 |
| `Ome.Platform.Ios.Tests/` | 平台层单测（Windows/Linux/macOS 都能跑） |
| `Ome.Engine.Ios.Tests/` | 编译**打过补丁的上游文件**，测三处阻断点的判定表与接线契约 |
| `Host/` | 编进 Godot 程序集的胶水（`OME_IOS_PLATFORM` 条件），是 Godot 与 iOS 唯一相遇的地方 |
| `native/ome_lifecycle_bridge.mm` | UIKit 生命周期通知 → 平台层的原生桥 |
| `Ome.Platform.Ios.props` | 游戏工程在 iOS 条件下 import：定义 `OME_IOS_PLATFORM`、引用平台层、链接 `Host/*.cs` |
| `Ome.Ios.Native.props` | 游戏工程在 iOS 条件下 import：把 FFmpeg shim 的静态库链进 NativeAOT 镜像（`DirectPInvoke` + `NativeLibrary`） |

## 三处硬阻断点（详细分析见 internal `IOS-BLOCKERS.md`）

| # | 阻断点 | 落点 | 验收 |
| --- | --- | --- | --- |
| 1 | `OwnLibrary` 用 `DllImport("libdl.so.2")` 反查自身库目录 | 补丁 `0003`：新增 `NativeImageLocation`（判定表），`OwnLibrary.Find` 改走 `Locate(...)`；Apple 移动平台返回 null，不进入 `dladdr` | `Ome.Engine.Ios.Tests` 的 `NativeImageLocationTests` / `OwnLibraryTests`；产物 `nm`/`otool -L` 无 `libdl` |
| 2 | Win32 窗口语义（位置/尺寸/菜单条/系统菜单） | 补丁 `0005`：`IWindowDevice` 加默认成员 `SupportsWindowedMode` / `SupportsMenuChrome`，新增 `WindowDeviceCapabilities`；`Main.ScreenMode.cs` 改为按能力短路 | `WindowDeviceCapabilitiesTests`（设备/手机/无 chrome 三种设备）；`EnginePatchWiringTests` 守住三处调用点 |
| 3 | FFmpeg 走 `NativeLibrary.Load(文件路径)` | 补丁 `0004`：`FfmpegLibraryBindingPlan`（静态/文件两态、文件名、候选顺序、RID 表）；iOS 构建定义 `OME_IOS_STATIC_NATIVE`，**不装** `SetDllImportResolver`；补丁 `0006` + `Ome.Ios.Native.props` 走 `DirectPInvoke` | `FfmpegLibraryBindingTests`；`NativeArchiveContractTests`（9 符号 / 6 个 .a / 顺序与工程名一致） |

## 构建侧要做的四件事

1. **打补丁**（子模块保持干净，补丁是唯一真源）：

   ```bash
   bash tools/ios/apply_engine_patches.sh        # 0001~0006 按序应用到 upstream/
   bash tools/ios/apply_engine_patches.sh --revert   # 本地回到 pinned 上游
   ```

2. **staging overlay**：`overlay/godot/Ios/Diagnostics/*.cs` 复制进 `upstream/godot/Ios/Diagnostics/`（补丁 `0001`、`0002`
   的宿主代码引用这些类型，缺失时编译不过）。

3. **产出 FFmpeg 静态库**：`.github/workflows/ios-ffmpeg.yml` 的 artifact `ios-ffmpeg-arm64-<sha>`，解包到
   `build/ios-ffmpeg-dist/`（或 `-p:OmeIosNativeLibraryDir=<lib 目录>/`）。缺库时构建**在这里失败**并指名要下哪个 artifact，
   不会拖到链接期才报 `undefined symbol`。

4. **发布引擎**（macOS runner）：

   ```bash
   dotnet publish godot/OME.csproj -c ExportRelease -r ios-arm64 --self-contained true \
     -p:GodotTargetPlatform=ios
   ```

   Do **not** pass `-p:PublishAot=true` or `-p:NativeLib=Shared`: they are global properties and would reach the
   engine's plain-SDK library projects, where the SDK refuses AOT for `ios-arm64` (NETSDK1203). `Godot.NET.Sdk`'s
   iOS props already set `PublishAot=true` + `PublishAotUsingRuntimePack=true` for the game project, and upstream's
   `OME.csproj` derives `NativeLib=Shared` from it — verified with `dotnet msbuild -getProperty:PublishAot`.

   产物是 `OME.dylib`（D-006 修订 A：无 JIT，不要求 `.a` 形态），由 Godot 导出插件内嵌成 framework。
   FFmpeg 的六个 `.a` 链进**同一个**镜像，因此 IPA 里没有第三方 dylib。

## 验收断言（源码层可查的）

| 断言 | 方式 |
| --- | --- |
| 引擎镜像导出 9 个 shim 符号 | `nm -gU OME.dylib \| grep -E '_(ome_movie\|ome_sound)'` → 9 行 |
| 无 `libdl` 依赖 | `otool -L OME.dylib \| grep -c libdl` → 0（且 `libSystem` 里也没有 `dladdr` 调用点） |
| IPA 内无桌面原生库 | `unzip -l *.ipa \| grep -E '\.(so\|dll\|dylib)$'` → 只有系统 framework |
| AOT 事实成立 | 真机日志出现 `[engine] aot=True`（`EngineIntegration.LogStartup`），紧跟 `runtime=` 与 `entry=godotsharp_game_main_init` |

## 本机验证（Windows 可跑，不需要 macOS）

```powershell
. D:\Open-work\openmaid\internal\tools\dev\dotnet-env.ps1   # .NET 10.0.404
bash tools/ios/apply_engine_patches.sh
dotnet test platform/ios/Ome.Platform.Ios.Tests
dotnet test platform/ios/Ome.Engine.Ios.Tests
# 引擎侧编译（含 AOT 分析器）：只做 C# 编译检查时关掉静态库存在性闸门
dotnet build upstream/godot/OME.csproj -c Release -p:GodotTargetPlatform=ios -p:OmeIosRequireNativeArchives=false
```

`OmeIosRequireNativeArchives=false` 只用于编译检查；真实导出**不要**设置它，否则缺库会留到链接期。

## 诊断包（运行时这一半）

契约是 `internal/docs/ios/DIAGNOSTICS-SCHEMA.md` v1，交接清单在
`internal/docs/ios/DIAGNOSTICS-HANDOFF-2026-12-02.md`（内部文档，不进本仓库）。这里只记运行时要守的东西。

- **位置**：`<Documents>/OpenMaidLogs/Diagnostics/`（Files App 可见，靠导出时的
  `UIFileSharingEnabled` + `LSSupportsOpeningDocumentsInPlace`）；导出包在 `<Documents>/OpenMaidLogs/exports/diag-<utc>.zip`。
- **运行时写**：`build.txt`、`scene.txt`、`log-NNNN.txt`、`crash.txt`、`index.json`、`frames/NNNN/` 的**目录与校验**
  （按契约保留 20 帧、日志合计 20 MB、zip ≤ 50 MB）。
- **前端写**：`frames/NNNN/` 里的 `shot.png`、`pass-<layer>.png`、`drawtrace.jsonl`、`manifest.json`；运行时只做
  `FrameIndex.ValidateFrame` 只读校验，**不生成 manifest**。
- **不常开**：契约 §6 禁止常开自动记录。只有三种触发：用户手动、断言/异常、场景切换抽样（每 50 次）。
- **入口**：`IosHost.RequestCapture(CaptureTrigger.Manual, "user")` 请求一帧，`IosHost.Diagnostics.Export(saveDirs)`
  产出 zip；断言用 `IosHost.RecordAssertion(message)`，场景用 `IosHost.RecordScene(script, mode, chapter)`。

**尚未接上的两块（属前端/原生桥，不在运行时）**：① 用户能按到的「抓一帧」按钮（现在没有任何调用点，`DiagnosticsTriggers.RequestManual()`
存在但没人调）；② 导出后的 `UIActivityViewController` 分享面板。它们缺着，真机就一次也产不出 `frames/0001/`。
