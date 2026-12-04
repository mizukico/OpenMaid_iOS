# OpenMaid App 图标（三版候选）

深蓝底 + 白色 O / 女仆头饰 / 白色翅膀，圆角方底，无文字。风格数值随 `docs/CONTROL-PAD-STYLE.md`：
主色取 `#2d3a6b` 家族（渐变 `#3a4a86 → #2d3a6b → #1e2a52`），圆角 56/256，白色 `#ffffff`。

## 文件

| 版本 | 源文件 | 预览 |
| --- | --- | --- |
| A 徽章式 | `icon-A-badge.svg` | `A_1024.png` / `A_180.png` / `A_60.png` |
| B 展开式 | `icon-B-spread.svg` | `B_1024.png` / `B_180.png` / `B_60.png` |
| C 淡翼式 | `icon-C-faint.svg` | `C_1024.png` / `C_180.png` / `C_60.png` |

三版均为 `viewBox="0 0 256 256"`、`width/height=1024`（矢量，可无损放大到任何尺寸）。

## 差异一句话

- **A**：翅膀贴着 O 的两侧向上收，四片短羽，重心在环本身，60px 下是「带小翅膀的 O」。
- **B**：翅膀向两侧大幅展开、五片长羽，Eushully 那种舒展感，60px 下轮廓最强。
- **C**：O 与头饰是主体，翅膀退成 16% 不透明度的背景扇形，60px 下几乎只剩 O（缩放最安全）。

## 共同的技术点

- O 是空心环：翅膀用 `mask` 把环内圆（r≈47–49）挖掉，任何图形都不会从环洞里透出来。
- 头饰先画、环后画：环的描边盖住头饰两端，衔接处没有豁口；头饰顶端三颗圆珠。
- 羽毛都是带弧度的细长叶形（贝塞尔），不是锯齿三角；每侧 A=4 片、B=5 片、C=4 片（背景层）。
- 圆角方底用 `clipPath` 裁切，PNG 四角透明。

## 重新渲染

```
cd D:\Open-work\bots\build\assets\icon
py -3 render-icons.py            # 用本机 Chrome headless，输出 1024/180/60 三档
```

脚本会把 SVG 的 `width/height` 固定成目标像素再截图（Chrome 在小窗口下会钳制窗口宽度，
用 `100vw` 会让 180px 那档截到空白角落——这是踩过的坑）。每张 PNG 会打印白色像素占比，
三档数值应基本一致，说明缩放没有糊掉细节。

## 落地顺序（尚未执行）

上游的 `upstream/godot/assets/ome-icon.svg` 不动。等选版后：stage 覆盖该文件 + 导出 preset 指定 AppIcon
+ 包内断言（AppIcon 不是默认图）再用。
