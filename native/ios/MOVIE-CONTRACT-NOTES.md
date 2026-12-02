# 影片播放契约（MPEG-PS → Godot）

`.MPG`（MPEG program stream，MPEG-1 Video + MP2）由 `ome_movie` shim 解码，经引擎的 movie native 送进 Godot。这份文件是 iOS 侧必须遵守的边界；帧/音频的验收向量在内部文档与 `movie-vectors-*.json` 里（不进版本库）。

## ABI：9 个符号的调用顺序

签名以 `upstream/native/ome_movie_ffmpeg/ome_movie.h`（ABI 4）为准，调用顺序以引擎 `FfmpegMovieSession` 为准：

| 顺序 | 符号 | 要点 |
| ---: | --- | --- |
| 1 | `ome_movie_abi_version` | 必须 `== 4`，否则拒绝播放 |
| 2 | `ome_movie_open` | 传入整个文件字节；返回 0 成功并给出 `ome_movie_info`（宽高/时长/帧率/音轨参数） |
| 3 | `ome_movie_seek` | 仅起点 > 0 时调用；精度由解码端 preroll 保证 |
| 4 | `ome_movie_decode_video` | 循环；`1`=有帧、`0`=EOF、`-3`=缓冲不足、其它=错误 |
| 5 | `ome_movie_decode_audio` | 循环；容量单位是帧；`-3` 时按 `out_frames` 扩容重试 |
| 6 | `ome_movie_last_error` | 只在出错时读一次，立即复制字符串 |
| 7 | `ome_movie_close` | 播放结束/释放时一次；之后不得再用该句柄 |
| 8 | `ome_sound_decode` | 音效文件整段解码（xWMA/WAV），**影片路径不走它** |
| 9 | `ome_sound_free` | 释放 `ome_sound_decode` 交出的 PCM |

## 视频帧：出 shim 即 RGBA8、紧凑、自上而下

- shim 内部用 libswscale（`SWS_BILINEAR`）转到 `AV_PIX_FMT_RGBA`，再逐行拷成 `width*4` 行距、第 0 行是画面顶部。
- iOS 侧**不做任何像素转换**：直接 `Image.CreateFromData(w, h, false, Image.Format.Rgba8, pixels)` → `ImageTexture.CreateFromImage`。
- 别和 AGF 混淆：AGF 是 BGR 自底向上（解码器内翻转），影片不是。两条路径不要共用翻转逻辑。

## 音频：float32 交织立体声，源采样率，走 AudioStreamGenerator

- shim 每次给一块 float32 交织 `L R` 样本，采样率 = 影片音轨（本作 44100），声道固定 2。
- 进 Godot 用 `AudioStreamGenerator`（`MixRate` = 影片采样率、0.25 s 缓冲）+ `AudioStreamPlayer`，逐样本 `Vector2` 推 `PushBuffer`；**不用 `AudioStreamWAV`**。
- 已播位置 = `GetPlaybackPosition() + GetTimeSinceLastMix() - outputLatency`，用它驱动视频时钟。

## 时钟：音频为主，视频跟随，不丢帧

- 有音轨时：音频线程解码到有界队列，`AdvancePlaybackClock(已播毫秒)` 放行视频线程；视频线程等到达 PTS 才把新帧替换进「最新帧」槽。
- 无音轨时：墙钟秒表节拍。
- 首帧解码后不等节拍；**首块 PCM 要等首帧上屏之后**才推。
- 宿主的每一帧回调只做：`ServiceFrame()` → 取最新帧上屏。不要按宿主帧率重排或丢帧。

## 验收

用 `MVE001A.MPG`（无音轨，10 帧 YUV/RGBA 哈希）与 `MVB004.MPG`（带 MP2，10 帧 + 1 秒 PCM 哈希）逐帧/逐块对拍：

- YUV 哈希一致 = 解码正确；RGBA 不一致而 YUV 一致 = 只在色彩转换（swscale 版本/参数）。
- S16 一致而 F32 不一致 = 只在 swresample 转换；两者都不一致 = 解码或输入切片有问题。

向量文件与生成脚本在内部工作区（`internal/tools/ios/movie-vectors.py`、`internal/docs/ios/movie-vectors-*.json`），哈希只对零售数据成立，因此不随仓库发布。
