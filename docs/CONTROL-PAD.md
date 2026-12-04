# 屏幕辅助按键面板（iOS，无键盘）

手机没有 Esc / Ctrl / 右键 / 滚轮，游戏里就按不出来。面板把每个按钮变成**真实的 Godot 输入事件**，
再用 `Input.ParseInputEvent` 送进输入管线——和 OS 事件同一条路，引擎的 `Main._Input` 照常处理。

## 映射表

| 按钮 | 注入的事件 | 引擎入口（stage 源码） | 真机日志 |
| --- | --- | --- | --- |
| `ESC` | `InputEventKey{PhysicalKeycode=Key.Escape, Keycode=Escape, Pressed=↓/↑}` | `Main._Input` → `Win32VirtualKeyTranslator` → vk `0x1b` → `_waits.Key(0x1b, pressed)`；按下时还会 `RequestUnforcedClose()`（与真键盘一致） | `[pad] press kind=Key code=Escape` / `[pad] release …` |
| `Ctrl（按住跳过）` | 同上，`Key.Ctrl`；按下只发 down，抬手发 up | vk `0x11` → `_waits.Key` → `InputBindings` 的 held mask → `SkipAndAuto` 快进 | `[pad] press … code=Ctrl` / 抬手 `[pad] release …` |
| `回车` / `空格` | `Key.Enter` / `Key.Space`（含 `Unicode`） | vk `0x0d` / `0x20` | `[pad] press kind=Key code=Enter` |
| `右键` | `InputEventMouseButton{ButtonIndex=Right, Position=游戏区中心, Pressed=↓/↑}` | `_waits.MouseButton(1, pressed, x, y)` | `[pad] press kind=MouseButton code=right` |
| `滚轮上/下` | `InputEventMouseButton{WheelUp/WheelDown, Factor=1}` | `_waits.MouseWheel(±120)` | `[pad] press kind=Wheel code=wheel-up` |
| `Tab`、`↑ ↓ ← →` | `Key.Tab` / `Up`/`Down`/`Left`/`Right`（方向键按住语义） | vk `0x09` / `0x25`–`0x28` | `[pad] press/release kind=Key code=Up` |
| 字母、数字、`.` `-` `_` `@` | `InputEventKey{Keycode=PhysicalKeycode=Key.X, Unicode='x'}` | 字母/数字 vk 同值，标点走 `0xba`–`0xde` 等；`Unicode` 供 Godot 自己的文本控件 | `[pad] press kind=Key code=A` |
| `退格` | `Key.Backspace` | vk `0x08` | `[pad] press kind=Key code=Backspace` |

**打字的边界**：引擎自己的存档命名对话框是 Godot 的 `LineEdit`，字符页的 `Unicode` 让它可以真正输入；
游戏内若还有别的原生文本输入（不经 Godot 控件），只会收到 VK、不上屏——所以字符页在**没有输入框获得焦点时整体灰显**
（`[pad] text-page available=0`），不假装能打字。焦点一到就启用（`available=1`）。

## 位置与几何

- 收起：右上角一个 64×64 按钮，在安全区内，且**不落进底部 30% 的对话文字带**（gate 断言 `band=0`）。
- 展开：安全区下半屏、半透明底、带「收起」；面板与其控件必须全在安全区内且互不重叠。
- 收起时若还按着 Ctrl/方向键，会先补发 release，避免引擎一直快进。

## 配置

按键清单集中在 `platform/ios/Ome.Platform.Ios/ControlPad/ControlPadLayout.cs`（一个文件）：
加 F5 快存 / F9 读档只需加一行 `new("f5", "F5", PadInputKind.Key, "F5")`。UI 代码不硬编码任何键。

## 验证

- 单测：`ControlPadTests`（每键按下/抬起一次、按住只 down、滚轮一格一事件、关闭面板释放全部、字符页内容）。
- 冒烟：用例 `M`（1565×720 + 安全区 111/0/111/35.8）与 `N`（844×390）——收起/展开几何、无重叠、
  55 个按键全走一遍、日志里 55 次 press / 53 次 release（两个滚轮格没有 release）、字符页灰显与启用两态。
