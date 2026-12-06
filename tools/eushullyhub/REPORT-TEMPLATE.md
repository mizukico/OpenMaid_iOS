# 出包报告模板（OME 线 / EushullyHub）

按 OME总管 2026-12-07 的裁决修订：**按钮数量与顺序不在包内断言，改由运行时日志判据**。

## 一、包内断言（只留能真正判别的）

| # | 断言 | 判据 | 为什么有效 |
|---|---|---|---|
| 1 | bundle id | `CFBundleIdentifier == io.github.eushullyhub` | 替身/旧 id 会装成另一个 App |
| 2 | App 内版本 | `CFBundleShortVersionString == <本版>` 且 ≠ 模板默认 `0.2.0`、≠ 上一版 | 用户按版本号认包 |
| 3 | 构建号 | `CFBundleVersion` ≠ `1` | `1` 说明没注入 run_number，装过更高 build 会被 iOS 拒装 |
| 4 | 架构 | arm64，thin，无 armv7；zip 内模式 `0o755` | 缺可执行位是装后闪退的典型根因 |
| 5 | 图标色 | CgBI 解码后中心像素 `B > R + 20` 且 `B > 80` | 防止图标被换回旧深灰图 |
| 6 | 关键符号 | `ZControlOverlay` / `GameModifierView` / `PDFKit`（链接）在二进制且不在 `__DWARF` | 证明控制层与 PDF 阅读器真的编进包 |
| 7 | 资源清洁 | 无 `.DS_Store` / `__MACOSX` / dSYM；`Assets.car`、`PkgInfo`、启动屏声明齐全 | 装出来不白图标、不夹垃圾 |

## 二、运行时判据（按钮数量与顺序，交给验收台在 GHA 日志里判）

前端已加日志行：

```
[ZControl] sideButtons count=%d last=%@ form=%@
```

验收台判三条：
1. `count=8`（8 个按钮；7 按钮版为 `count=7`，属上一版）
2. `last=` 是攻略入口按钮
3. `form=sidebar` 与 `form=floating` 两种形态各出现至少一条

## 三、已废弃的断言（不要再用，原样保留在此说明原因）

| 废弃项 | 为什么无效 |
|---|---|
| `zcontrol.button.7` | 源码只有前缀字面量 `"zcontrol.button."`，序号是运行期插值 `\(sideButtons.count)`；全仓不存在 `zcontrol.button.<数字>` 字面量，8 按钮正确时也搜不到 |
| `book.closed` | 胶囊用 `book.closed.fill`，字符串包含它，7 个按钮时也命中，永远为真 |

## 四、报告格式（交付时照抄这几段）

```
commit / 两个 run id 与结论 / 包路径与字节数 / sha256 / 版本与 build / 包内断言逐条（期望-实测-结果）/
运行时判据（count / last / form，若本版已加日志）/ 同步盘目录列表 / 已知未修项（如实写，不写「已修好」）
```
