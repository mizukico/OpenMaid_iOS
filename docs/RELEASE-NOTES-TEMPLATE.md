# 发布说明模板

> 用途：每次发布（GitHub Releases）按本模板填写 release notes，保证「NOTICE 承诺的重链接材料」在每次发布里都有据可查。
> 使用方式：复制「正文模板」一段，把 `{{…}}` 全部替换；占位符取值见下面的对照表。
> **不要把哈希值写死进本文件**——`.a` 每轮字节不同（`ar` 带时间戳），IPA 也每次重新签名时间不同，哈希必须逐次从产物里取。

## 占位符对照表

| 占位符 | 含义 | 从哪里取 |
| --- | --- | --- |
| `{{release_tag}}` | 发布标签，如 `v0.2.0` | 发布时指定的 tag |
| `{{release_date}}` | 发布日（UTC，`YYYY-MM-DD`） | 发布时填写 |
| `{{ipa_run_id}}` | 打出 IPA 的那次 Actions 运行 | `.github/workflows/ios-build-release.yml` 的运行 URL 末尾数字 |
| `{{git_commit}}` | 打包所用提交 | `build-info.json` → `gitCommit` |
| `{{git_branch}}` | 打包所用分支 | `build-info.json` → `gitBranch` |
| `{{xcode}}` | 实际 Xcode 版本 | `build-info.json` → `xcode` |
| `{{ios_sdk}}` | 实际 iPhoneOS SDK 版本 | `build-info.json` → `iosSdkVersion` |
| `{{minimum_os}}` | IPA 声明的系统下限 | `build-info.json` → `minimumOsVersion` |
| `{{ipa_file}}` | IPA 文件名 | `build-info.json` → `ipa` |
| `{{ipa_bytes}}` | IPA 字节数 | `build-info.json` → `ipaBytes` |
| `{{ipa_sha256}}` | IPA 的 SHA256 | `build-info.json` → `ipaSha256`，与 `SHA256SUMS.txt` 必须一致 |
| `{{sha256sums_verify}}` | 校验命令 | 固定为 `shasum -a 256 -c SHA256SUMS.txt` |
| `{{ffmpeg_run_id}}` | 构建 FFmpeg 静态库的那次 Actions 运行 | `.github/workflows/ios-ffmpeg.yml` 的运行 URL 末尾数字 |
| `{{ffmpeg_version}}` | FFmpeg 版本 | `ARTIFACTS.txt` 第 2 行，或 `relink/configure-line.txt` 所在构建的 `BUILD-CONFIG-ios-arm64.txt` |
| `{{ffmpeg_source_sha256}}` | FFmpeg 源码 tarball 的 SHA256 | `ARTIFACTS.txt` 第 2 行括号内 |
| `{{ffmpeg_configure_sha256}}` | 本次 configure 行文件的哈希 | `ARTIFACTS.txt` → `relink/configure-line.txt` 行的 sha256 |
| `{{ffmpeg_toolchain}}` | 构建静态库用的工具链 | `ARTIFACTS.txt` 第 3 行（Xcode / SDK / 部署目标） |
| `{{ffmpeg_tarball}}` | 静态库+头文件包名 | `ARTIFACTS.txt` → `ome-ios-ffmpeg-<版本>-arm64-lgpl-static.tar.gz` 行的文件名 |
| `{{ffmpeg_tarball_sha256}}` | 该包 SHA256 | `ARTIFACTS.txt` 该包名的 sha256 列 |
| `{{relink_count}}` | 重链接材料文件数 | `ARTIFACTS.txt` 中 `relink/` 开头的行数 |
| `{{relink_manifest}}` | 重链接材料逐项哈希 | `ARTIFACTS.txt` 中 `relink/` 开头的行，原样贴入 |
| `{{relink_check}}` | 重链接验证结论 | 该 runs 的 `RELINK-CHECK.txt`（末行 `relink: OK`） |

> `ARTIFACTS.txt` 与 `relink/` 都是 `ios-ffmpeg.yml` 那次运行上传的 artifact 内容；`build-info.json` 与 `SHA256SUMS.txt` 来自打包 IPA 的那次运行。两套是**不同 run**，不要混用同一个 run id。

---

## 正文模板

```markdown
# OpenMaid iOS {{release_tag}}（{{release_date}}）

未签名 IPA，需自行重签（SideStore / LiveContainer）。只含引擎与外壳，不含任何游戏数据、存档或角色素材。

## 1. 本次构建

- IPA 构建 run：`{{ipa_run_id}}`
- 提交：`{{git_commit}}`（分支 `{{git_branch}}`）
- 工具链：{{xcode}}，iPhoneOS SDK {{ios_sdk}}，最低系统 {{minimum_os}}

## 2. 安装包

- 文件：`{{ipa_file}}`
- 字节数：{{ipa_bytes}}
- SHA256：`{{ipa_sha256}}`

校验方式（与本页同目录下载 `SHA256SUMS.txt` 后）：

```sh
{{sha256sums_verify}}
```

## 3. FFmpeg

- 静态库构建 run：`{{ffmpeg_run_id}}`
- 版本：FFmpeg {{ffmpeg_version}}，源码 tarball SHA256 `{{ffmpeg_source_sha256}}`
- 构建工具链：{{ffmpeg_toolchain}}
- 配置摘要：`--disable-everything --disable-gpl --disable-nonfree --disable-version3`，仅启用 AGE 需要的 demuxer/decoder；完整 configure 行见 `relink/configure-line.txt`（SHA256 `{{ffmpeg_configure_sha256}}`）
- 许可证：LGPL v2.1 或更高版本；源码未做任何修改

## 4. 重链接材料（LGPL）

FFmpeg 以静态库链接进 app。为满足 LGPL 的「可重链接」要求，本次运行随附以下材料（共 {{relink_count}} 项）：

- `libome_movie_ffmpeg.a`、`ome_movie.o`：本工程自身的 shim 目标文件与静态库
- `libavformat.a`、`libavcodec.a`、`libswscale.a`、`libswresample.a`、`libavutil.a`：本次构建的 FFmpeg 静态库
- `configure-line.txt`：完整 configure 行
- `LINK.txt`：链接顺序、`-force_load` 用法与替换步骤

静态库包：`{{ffmpeg_tarball}}`，SHA256 `{{ffmpeg_tarball_sha256}}`。

逐文件哈希（取自该 run 的 `ARTIFACTS.txt`，**每轮不同，请以本次为准**）：

```
{{relink_manifest}}
```

重链接验证：该 run 用这批材料实际链接了一个 arm64 iOS 可执行文件并断言成功（`RELINK-CHECK.txt` 末行 `{{relink_check}}`）。

第三方替换 FFmpeg 后重链接的方法见 `LINK.txt`；本工程源码公开，可按仓库内的 `native/ios/bootstrap-ios.sh` 与 `build-ios.sh` 复现同一套库。

## 5. 校验与获取

- IPA 校验：`SHA256SUMS.txt`（`shasum -a 256 -c SHA256SUMS.txt`）
- 静态库与重链接材料：见第 4 节的包名与逐项哈希
- 已知限制：见仓库 README 的「已知问题」段
```

---

## 填写检查清单

- [ ] `{{ipa_sha256}}` 与 `SHA256SUMS.txt` 里的值逐字一致
- [ ] `{{ffmpeg_run_id}}` 与 `{{ipa_run_id}}` 是两个不同的 run，没有写混
- [ ] 第 4 节的逐项哈希来自**本次** `ARTIFACTS.txt`，不是上一轮抄来的
- [ ] `RELINK-CHECK.txt` 的末行确实是 `relink: OK`
- [ ] 没有把任何游戏数据、存档、证书或私钥写进说明或附件
