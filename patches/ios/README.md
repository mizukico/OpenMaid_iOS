# 补丁草案（待协调者评审）

本目录只放**给 upstream 的补丁草案**，不直接改 `upstream/` 子模块。评审通过后由协调者决定：进 `overlay/godot/`，还是在构建时对子模块打补丁。

已实测：每份补丁都在干净的上游文件上 `git apply --check` 通过，并已把应用后的工程整体编译过（见内部文档 RUNTIME-PLAN.md §4，本仓库不含文档）。

---

## 0001-godot-main-ios-host.diff

**改什么**：`godot/Main.cs`（2 处）、`godot/Main.Exit.cs`（1 处），全部包在 `#if OME_IOS_PLATFORM` 里，非 iOS 构建行为不变。

1. `Main._Ready`：iOS 上用 `IosHost.StartupArguments` 从沙盒取 `--game-root` / `--data-root`，替代「按当前工作目录/可执行文件目录去找游戏」。
2. `Main._Ready`：iOS 上编译掉 `LauncherHandOver.Decide` + `OS.CreateProcess` 那段（iOS 没有子进程，也没有 launcher）。
3. `Main.Exit._Notification`：把生命周期通知转给 `IosHost.HandleNotification`（原有 FOCUS_IN/OUT 处理保留）。

**为什么要改**：这三处是宿主里唯一「必须知道自己在 iOS 上」的地方；其余平台差异都在 `platform/ios/` 里，不碰引擎。

**怎么应用**（评审通过后二选一）：

```bash
# A. 打补丁（子模块只读时用构建期打补丁）
git -C upstream apply ../patches/ios/0001-godot-main-ios-host.diff

# B. 转成 overlay/godot/ 里的文件副本，由构建时覆盖（补丁作为来源记录）
```

**依赖**：Godot 工程要 import `platform/ios/Ome.Platform.Ios.props`（iOS 条件下），否则 `IosHost` 不存在、`OME_IOS_PLATFORM` 也未定义。

**已知未覆盖**（不在本补丁里，属产品化）：

- `Main.Screenshot.cs` 的桌面目录：iOS 上 `Environment.GetFolderPath(DesktopDirectory)` 返回空 → 截图功能自动禁用（不崩）。要做的话由宿主传 `--desktop-dir <沙盒>/Screenshots`，**不需要**改代码。
- `Main.cs` 里 `C:/Windows/Fonts/...` 的探测只影响开发期日志输出。
