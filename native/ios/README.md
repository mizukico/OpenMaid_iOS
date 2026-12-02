# iOS 媒体原生层（`native/ios/`）

上游 `native/ome_movie_ffmpeg/`（在 `upstream/` 子模块里）继续负责 Windows/Linux 共享库；这里是与它并行的 **iOS 静态库**构建，不给上游脚本加分支。

## 文件

| 文件 | 作用 |
| --- | --- |
| `dependency-ios-arm64.json` | FFmpeg 源码 pin（版本/大小/SHA256）、组件白名单、configure 参数、许可证约束、重链接材料清单 |
| `bootstrap-ios.sh` | 下载并校验 pinned tarball，解出干净源码树，打印路径 |
| `build-ios.sh` | 交叉编译 arm64 静态库 + `ome_movie` shim，做目标检查、打包、产出重链接材料 |
| `relink-check.sh` | 用产出的材料真的链接一个 arm64 iOS Mach-O，证明可重链接 |
| `link-manifest.py` | 从发布 tarball 里读出符号/组件/Mach-O 事实（LLVM 工具即可，任意平台），生成链接清单 |
| `published-relink-check.sh` | 对**已发布**的 tarball 做一次重链接 + 5 条 grep 硬断言（macOS） |
| `MEDIA-REQUIREMENTS.md` | 组件白名单的实测依据（游戏实际片源是什么编码，为什么不含 mpeg2video） |
| `AGF-DECODE-NOTES.md` | 图片（ACGF）解码：复用上游纯托管解码器的约束 + 12 条 RGBA 哈希回归向量 |
| `MOVIE-CONTRACT-NOTES.md` | 影片（MPEG-PS）播放契约：9 个 shim 符号调用顺序、帧/音频格式、音画同步责任、验收向量口径 |
| `DEVICE-SAMPLES-NOTES.md` | 真机验收抽样集：12 个样本覆盖全部播放路径，三级判定与失败三分法 |
| `PERF-BUDGET-NOTES.md` | 按真机 5.9 GB 上限反推的内存/吞吐预算：两档分配、图片 LRU 阈值、音频流式阈值、影片帧预算、三个真机指标 |
| `MDQK-DIFF-NOTES.md` | 《魔导巧壳》（SYS4443）与 SYS4438 的资源差异：结构/解码同构，106 个影片全为 MPEG-1；差异只在索引规模、CP932 日文正文、最大图尺寸 |
| `MDQK-HANHUA-NOTES.md` | 魔导巧壳汉化补丁（外挂 DLL）译文可抽性：离线不可抽，运行时内存可抽；三条路线与成本 |
| `ACGF-SIZE-MDQK-NOTES.md` | 巧壳大图：11 张超 2.36 MP、最大 4.0 MP；内存代价与「按作品配置阈值」建议 |
| `DEVICE-SAMPLES-MDQK-NOTES.md` | 巧壳真机验收抽样集：14 个样本覆盖图/影/音/文本，含 4 MP 与 48 kHz 音轨 |
| `.github/workflows/ios-ffmpeg.yml` | 在 `xcode-27` runner 上跑上面三步并上传 artifact；`workflow_dispatch` 时另外对某个 release 的 tarball 产出符号清单并复跑发布态链接冒烟 |

## 工具链口径

唯一来源是 `tools/ios/versions.lock.json`：

- `target.iosDeploymentTarget`（iOS 27）→ `-miphoneos-version-min`，可用 `IPHONEOS_DEPLOYMENT_TARGET` 覆盖做实验；
- `xcode.minimumIosSdk` → **硬性下限**，runner 的 SDK 比它旧时脚本直接失败，不会悄悄产出链不上的库；
- 实际 Xcode / SDK / clang 版本由 runner 提供，逐次写进 `BUILD-CONFIG-ios-arm64.txt`。

## 用法

```bash
# CI：两步
bash native/ios/bootstrap-ios.sh
bash native/ios/build-ios.sh "" build/ios-ffmpeg-dist

# 本机（macOS）：一步，bootstrap 的产物被自动复用
bash native/ios/build-ios.sh "" build/ios-ffmpeg-dist
```

产物：

```
build/ios-ffmpeg-dist/
├── ome-ios-ffmpeg-8.1.3-arm64-lgpl-static.tar.gz   （include/ + lib/*.a + FFmpeg-LICENSE.txt）
├── ...tar.gz.sha256
├── BUILD-CONFIG-ios-arm64.txt    configure 行、Xcode/SDK/部署目标、许可证与"未改源码"声明
├── VERIFICATION-ios-arm64.txt    lipo/otool/nm 实测输出与每个 .a 的字节数
├── RELINK-CHECK.txt              重链接验证结果
└── relink/                       供第三方重链接的材料（见下）
```

## 重链接材料（LGPL）

`NOTICE` 承诺第三方可替换 FFmpeg 后重链接，`relink/` 就是这句话的兑现物：本工程的
`ome_movie.o` + `libome_movie_ffmpeg.a`、五个 FFmpeg `.a`、`configure-line.txt`、`LINK.txt`（链接顺序与替代步骤）。

`relink-check.sh` 用这堆材料链接一个调用 `ome_movie_abi_version` / `ome_movie_open` 的 arm64 iOS 可执行文件，并验证：单架构 arm64、动态依赖只有 `libSystem`、无未解析的 `av*/sws*/swr*` 符号。任何一项不满足就失败——材料「存在」不算数，「能链上」才算。

发布之后还有两道独立核对：

```bash
python3 native/ios/link-manifest.py --lib-dir <解开>/ome-ffmpeg/lib --json manifest.json
bash native/ios/published-relink-check.sh <下载的 tarball> PUBLISHED-RELINK-CHECK.txt
```

前者不信任 configure 行：它从 `.a` 本身取导出符号、shim 的 44 个 FFmpeg 未定义符号是否全部解析、codec/demuxer/parser 注册表里真正有哪些组件、所有目标文件是否 `platform ios` + `minos 27.0`、有没有 GPL/非自由组件符号；后者对**发布字节**复跑链接冒烟。`ios-ffmpeg.yml` 的 `published-symbols` / `published-relink` 两个 job 把这两步绑到某个 release tag 上（`-f release_tag=<tag>`），run 的 artifact 就是清单本身。

## 音频解码与音频会话验收

OGG/Vorbis 与 WAV 不走 FFmpeg，走 Godot 原生解码器；iOS 的出声链路是 CoreAudio。模块/驱动是否真的编进了导出模板，只能看 IPA 本身：

```bash
python3 tools/ios/check-ipa-audio.py dist/OpenMaidSpike-release.ipa [--project-godot <导出所用 project.godot>]
```

13 条断言：4 条解码（模块特征串 + ClassDB 类名）、2 条驱动（`AudioDriverCoreAudio`、启动串）、2 条会话类别代码路径、1 条中断监听、2 条托管绑定、1 条 **session policy 反向断言**、1 条 Info.plist `UIBackgroundModes` 与期望值比对（默认期望没有 `audio`，即切后台暂停）。

反向断言要求：Info.plist 与导出项目（`--project-godot`）里**不得出现** `Playback` 或 `general/ios/session_category=3`，出现即 FAIL。不给 `--project-godot` 时这一条标 N/A（会话类别值只存在于导出后的项目设置，IPA 里读不到），其余照判；退出码只反映 FAIL。

结果分 PASS / FAIL / N/A；出包验收要求 0 FAIL，提供 `--project-godot` 时要求 13/13 PASS。

| 依据 | 出处 |
| --- | --- |
| `vorbis` 模块全平台可建 | Godot `4.7-stable` `modules/vorbis/config.py`、`modules/ogg/config.py` |
| 模块默认启用 | `SConstruct`（`modules_enabled_by_default` 默认 true，开关默认取 `can_build`） |
| 会话类别默认 Ambient、设置项 | `core/config/project_settings.cpp:1760`（默认 0）、`drivers/apple_embedded/app_delegate_service.mm:100-125` |
| 中断 → 停/起音频 | `app_delegate_service.mm:130-140`、`drivers/apple_embedded/os_apple_embedded.mm:774-807` |

**产品决定：保持默认 Ambient，不设 `session_category`、不加 `UIBackgroundModes`。** 拨硬件静音键即无声是预期行为（用户要求能直接掐掉声音），排查无声时先看静音键，再查系统音量、总线音量，最后才怀疑解码。

## 脚本自己会检查什么

- 源码 tarball 的大小与 SHA256 必须等于清单，源码树每次重建；
- 5 个 `libav*.a` 是 arm64 且**不含模拟器切片**（`x86_64`/`i386` 一律失败）；
- 取样对象的 `LC_BUILD_VERSION` 平台必须是 **iOS**（也接受旧式 `LC_VERSION_MIN_IPHONEOS`），macOS 平台一律失败；
- `libome_movie_ffmpeg.a` 导出全部 9 个 ABI 符号，少一个就失败且**不打包**；
- shim 的未定义符号只落在 FFmpeg 与 libSystem 内；
- 每个 `.a` 的字节数写进 `VERIFICATION`，体积变化可见。

## 集成时的链接顺序

```
libome_movie_ffmpeg.a  libavformat.a  libavcodec.a  libswscale.a  libswresample.a  libavutil.a
```

- 纯 C 静态库，**不需要** `-lc++`、`-lz`、`-lbz2`、`-llzma`、`-liconv`（都已 `--disable-*`），除 `libSystem` 外无系统依赖；
- 托管侧 `DllImport` 在 iOS 上要解析到 app 主镜像里的符号（`__Internal`），链接器若把无人引用的对象丢掉，给静态库加 `-force_load`；
- 静态库必须进 **Xcode target 的 Link Binary With Libraries**，不能放资源目录。

## 不要做

- 不要把桌面 `.dll`/`.so` 放进 IPA；
- 不要 `--enable-shared`（iOS 走静态链接）；
- 不要启用 `--enable-gpl` / `--enable-nonfree` / `--enable-version3`；
- 当前组件集不含 `h264`/`aac`（专利，且首批目标游戏用不到）；
- 不要把任何商业游戏资源当测试素材。
