# OpenMaid iOS

把 [Open Maid Engine](https://github.com/concopuffs/OpenMaidEngine)（OME）移植成可在 iPhone / iPad 上本地运行的独立 iOS 应用。

用户把自己合法拥有的 Eushully 游戏数据通过「文件」App 放进应用沙盒，离线在设备上运行；不需要 Windows 模拟层，不需要连接 PC。

> **本仓库不含任何商业游戏数据。** 游戏资源、存档、签名证书一律不进仓库、不进 CI 日志、不进发布产物。

## 状态

Phase 1（构建链验证）已通过：GitHub Actions 的 `xcode-27` runner 能产出**未签名 IPA**，可经 SideStore / LiveContainer 自签装到真机。
引擎接入（NativeAOT 静态链接、平台层、文字渲染）进行中。

## 技术基线

| 项 | 值 |
| --- | --- |
| 上游仓库 | `concopuffs/OpenMaidEngine`，分支 `develop` |
| 上游基线 commit | `8338af863bee55cadf4afb3525f4c562aecd6c94`（v0.14.0，2026-12-01） |
| .NET SDK | `10.0.404`（见 `spike/global.json` 与 `tools/ios/versions.lock.json`） |
| 目标框架 | `net10.0` |
| Godot | `4.7-stable-mono`（版本与 SHA 固定在 `tools/ios/versions.lock.json`） |
| 部署目标 | iOS 27 |
| 签名 | **不签名**。产物是干净的 `Payload/*.app` 打包，由用户自行重签 |

## 仓库结构

```
upstream/           git submodule，指向上游 OpenMaidEngine（只读，不直接改）
overlay/            叠加到上游构建树上的 iOS 文件（新增/覆盖）
patches/            对上游文件的补丁，保持「最小改动 + 可 rebase」
platform/ios/       iOS 平台适配层：沙盒路径、生命周期、文件访问、原生桥接
spike/              Phase 1 最小 Godot C# iOS 验证工程（也是当前 CI 的构建对象）
native/ios/         FFmpeg iOS 静态库构建脚本与版本锁定
tools/ios/          构建脚本：拉取 Godot、导出 Xcode 工程、无签名归档、打包 IPA、卫生检查
tools/native/       离线分析工具：进程内存转储的中文候选扫描与日文对齐（不带任何游戏文本）
.github/workflows/  CI：core check（Linux）、debug/release 构建与发布（macOS xcode-27）
```

**集成方式**：上游以 submodule 锁定 commit，iOS 改动以 `overlay/` + `patches/` 叠加到构建树上，不改 submodule 内的文件。上游更新时只需移动 submodule 指针并 rebase 补丁。

## 构建

本机不需要 Mac。所有 Xcode / iOS 构建在 GitHub Actions 完成：

- **触发**：Actions 页面手动 `Run workflow`，或提交信息带 `[ios-build]` / `[ios-release]`
- **runner**：`xcode-27`（GitHub 托管，Xcode 27.x / iOS SDK 27.x）
- **产物**：`openmaid-ios-spike-{debug,release}-<run>` artifact，内含 `OpenMaidSpike-{debug,release}.ipa`

脚本也可以本地跑（需要 macOS + Xcode 27）：`bash tools/ios/build_ios.sh release "" "" ./artifacts`。

## 安装（未签名 IPA）

1. 从 [Releases](../../releases) 下载 `OpenMaidSpike-*.ipa`
2. 用 SideStore 自签安装；或把 IPA 放进 LiveContainer 内安装
3. 首次启动按提示导入游戏数据

## 游戏数据

**不进 IPA，也不进仓库。** 安装后把数据放进应用沙盒：

```
Documents/Games/<game-slug>/      # 例如 arterial/
```

首启会校验必需文件、`SYSTEM4.BIN` 里的引擎版本串（如 `SYS4438`）与可用磁盘空间。多游戏可共存，一次运行一个。

## 诊断

应用内置可导出的诊断包（运行日志、崩溃记录、整帧截图、分层渲染 dump、绘制轨迹），用于问题定位。导出只由用户主动触发，内容不含游戏数据与存档本体。

## 许可与法务

- 本项目自有代码：MIT，见 [LICENSE](LICENSE)
- 上游 OME：MIT
- 视频解码：FFmpeg，LGPL v2.1+（`--disable-gpl --disable-nonfree`），合规说明见 [NOTICE](NOTICE)
- 本项目只移植引擎，不附带、不分发任何游戏本体或游戏资源

## 随包字体（Noto Sans SC）

overlay/godot/shell/Assets/fonts/NotoSansSC-Regular.otf（8,331,336 B）随仓库分发，原因：

- **它是与游戏无关的开源字体**（SIL Open Font License 1.1），允许随软件分发与嵌入，只需保留
  NOTICE 里的许可声明；游戏自带的 AGE-EXTEND.TTF 属游戏资产，只在构建机本地注入，不入库。
- Godot 内置默认字体没有 CJK 字形，壳的四页与所有运行期创建的按钮都会渲染成空白；把字体放进
  仓库后，**CI 直出的包天然带字体**，不必再走本地改包路径，也不会出现「某次注入漏掉」。
- 路径固定为 es://Assets/fonts/NotoSansSC-Regular.otf，壳与游戏两个阶段都用这一个路径，
  运行期优先加载它，系统 PingFang SC 只作最后兜底；不写 Info.plist 的 UIAppFonts。

许可证与版权行见 NOTICE。
