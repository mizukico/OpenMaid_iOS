# AGF（ACGF）图片解码：移植要点与回归向量

iOS 侧图片不走 FFmpeg：`.AGF` 是 Eushully 自研容器，由引擎自带的纯托管解码器处理。这份文件记录移植时的三条约束和一组可复现的哈希向量；详细的格式解析与全量统计见内部文档（不进版本库）。

## 结论

**直接复用上游解码器，不重写、不引入第三方库。**

| 文件 | 入口 |
| --- | --- |
| `../upstream/engine/Ome.Engine/Sys4/AgfDecoder.cs` | `AgfDecoder.Decode(ReadOnlySpan<byte>, name, allowBmpAsAgf)` |
| `../upstream/engine/Ome.Engine/Sys4/LzssDecoder.cs` | 4 KiB 环形 LZSS，SYS4 索引与 AGF 各段共用 |
| `../upstream/engine/Ome.Engine/Sys4/BmpDecoder.cs` | `.AGF` 名下的 `BM` 载荷兼容路径 |
| `../upstream/engine/Ome.Engine/Sys4/PngDecoder.cs` | 语言包用 PNG 顶替图片 |

它们只依赖 `System.Buffers.Binary`（PNG 另加 `System.IO.Compression`），无 P/Invoke、无 `unsafe`、无 Windows API、无反射，.NET AOT / iOS 可直接编入。输出是 `RgbaImage(width, height, rgba)`，再走 `Image.CreateFromData(..., Image.Format.Rgba8, ...)`（`upstream/godot/GpuRetainedRenderer.cs:427`）。

## 三条不能省的约束

1. **按内容分流，不看扩展名**：`BM` → BMP，`ACGF` 或 `+0` 为 0 → AGF，`PNG` → PNG，`00 00 01 BA` → MPEG-PS。其他作品里存在 `.AGF` 名下实为 MPEG 的记录。
2. **alpha 直通**（straight，不预乘），否则半透明 CG 边缘发暗。
3. **8bpp 调色板是 BGRA 顺序**（`palette[p+2]=R, p+1=G, p+0=B`），不要按 RGBA 读；24bpp 像素是 BGR、行自底向上。

## 回归向量

对 `RgbaImage.Pixels` 求 SHA-256；iOS 侧解码同一批文件必须逐条相同。样本来自《创刻的脉动》零售数据，只列哈希，不含像素。

| 文件 | WxH | RGBA SHA-256 |
| --- | --- | --- |
| EV013AD.AGF | 1024x576 | `08f4b4fb711cf033f3e7f165dc73dc86633fcd2fad6b3f22df18a8ba79718508` |
| BG026AA.AGF | 1024x576 | `e2e2f90cc7e603ed2c3592bcfac18ba3d5e98b0162ee5883a7123ef21b1309a9` |
| AE817A.AGF | 2048x1152 | `89fdd8198c2f4c2f786d1407454e1dcc8ec72222d34aba1566368a1ad9445fb5` |
| ALF136A.AGF | 400x300 | `1d82fb2b284c94e6e3d85a547732ab2740a56b537084395c00efc34cc7c91c7a` |
| CD001LA.AGF | 260x363 | `43961a6760da1a466002cf6cecd3f6f750c0f7604aece2de36a00ed501c1a2df` |
| CD002AA.AGF | 260x363 | `79827c23c3848d5be71117a5ccee7ae3c67132a6f93751704e446a2fd45932a7` |
| CB092QA.AGF | 260x327 | `ac5d9c83c79c3ae3f4092884cc6a2c2f41d7ce3a125c0a04d4ec10451a003b9f` |
| CD164HB.AGF | 40x55 | `b37d32d23e862fb61312b18416cab5bf26c598aacc95dff61b02d77db8c9277e` |
| CF032BD.AGF | 200x121 | `a57d0255f248bd8fd0184930eb997d801908c12f40ec77767e3a8be00c7edc6a` |
| IT651AB.AGF | 40x55 | `dfbabafaee2fa35c9df2711279c2538707a5f0af6fbd1cdbf4cb298f1f3ba0f3` |
| $1$VIC080A.AGF | 600x518 | `39c18b6a01e5cc55980d73d8e8ea9b5c2b67a1ff45e9f0be1752595ba0af6b82` |
| $3$CA316AA.AGF | 4x4 | `82e2de613186ab630be446978a4a196b588d392d6057ba3541085ce5bda199be` |

覆盖：type 1/2、8/24bpp、info 与像素段各自压缩/未压缩、4×4 到 2048×1152、233 B 到 6.07 MB、主归档与 APPEND。

## 全量事实（同一次核对）

9,414 个 `.agf`（主索引 7,790 + APPEND 1,624）全部是真 ACGF（0 个 BMP、0 个 MPEG 伪装）；type1 1,912 / type2 7,502；8bpp 4,062 / 24bpp 5,352；每段可选 LZSS；**无 mipmap、无多帧**（文件长度与各段累加 9,414/9,414 严格相等）；`data_size == stride*height`、alpha 展开大小 `== w*h`、`+8` 字段全 0，结构异常 0。
