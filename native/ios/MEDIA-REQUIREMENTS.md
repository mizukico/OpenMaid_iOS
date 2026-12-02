# 媒体组件需求（实测依据）

`dependency-ios-arm64.json` 里的视频/音频组件白名单不是照桌面抄的，是被实际资源反推出来的。这份文件记录依据，改白名单前先读。

## 首批目标游戏实际需要什么

对《创刻的脉动》（AGE 4.38D）零售数据做过全量探测（2026-12-02）：

| 资源 | 数量 | 需要的组件 |
| --- | ---: | --- |
| 影片 `.MPG`（MPEG-PS） | 139 个（含 APPEND 层 6 个） | `mpegps` demuxer + `mpeg1video` decoder + `mp2` decoder |
| 影片音轨 | 127 个 mp2 / 12 个无音轨 | 同上；无音轨走 `has_audio=0` |
| 音频 `.OGG`（Vorbis） | 14,441 个 | **不经 FFmpeg**：Godot `AudioStreamOggVorbis` |
| 音频 `.WAV`（PCM16） | 358 个 | **不经 FFmpeg**：Godot `AudioStreamWav` |

**139/139 个影片全部是 MPEG-1 Video，0 个 MPEG-2**（ffprobe 全量探测，不是抽样）。所以：

- `--enable-decoder=…` 白名单**不包含** `mpeg2video`，这是有实测依据的裁剪，不是漏配；
- 将来若换片源（第二款游戏或 MPEG-2 重制），先对真实资源重跑一次探测，确有 MPEG-2 再按下面加：

```
--enable-decoder=mpeg1video,mp1,mp1float,mp2,mp2float,wmav2,mpeg2video
```

加 `mpeg2video` 不需要加 parser（`mpegvideo` 已启用），但它会改变产物哈希，必须重出静态库、重跑 `link-manifest.py` 与发布态链接冒烟，**不要原地替换已发布资产**。

## 怎么复核

产物的组件注册表（真正能被 `avcodec_find_decoder` 找到的那批）由 `native/ios/link-manifest.py` 打印：

```bash
python3 native/ios/link-manifest.py --lib-dir <解开>/ome-ffmpeg/lib
```

它读 `codec_list` / demuxer 列表 / parser 列表的重定位，而不是 configure 行——符号存在但没注册的组件（例如与 mpeg1video 共用 `mpeg12dec.o` 的 `ff_mpeg2video_decoder`）不会被算成覆盖。
