#!/usr/bin/env python3
"""Reads a device log folder and says whether the engine, the diagnostics and the prologue actually worked.

One command, no human judgement:

    python3 tools/ios/triage-logs.py --dir <pulled-logs>/
    python3 tools/ios/triage-logs.py --dir <pulled-logs>/ --verbose

It reads what a device produces — `ome-ios.log` (the app log), `boot.log` (the entry markers), any `log-NNNN.txt`
(the diagnostics log, which mirrors the app log verbatim) and, when present, the diagnostics package's `build.txt`
and `scene.txt` — and prints:

  * a per-item table: `PASS|FAIL|N/A  <item>  <observed>`;
  * one sentence: what actually happened;
  * the next step, naming what to look at or who has to fix it.

Every verdict is taken from the **newest** session and the **newest** launch attempt, because the app log appends across
launches: an older boot that started the engine must not certify a newer one that failed (W111's counter-example). The
naive `grep` reading is reported too, so the difference is visible when it matters.

Exit codes: 0 every required item passed, 1 something failed, 2 no log evidence at all.

Read-only; standard library only. The rules it applies are documented in `internal/docs/ios/TRIAGE-LOGS.md`.
"""

from __future__ import annotations

import argparse
import re
import sys
from pathlib import Path

# --- line formats -----------------------------------------------------------------------------------
# The app log (PlatformLog): "2026-12-02T12:00:00.123Z [INFO] [engine] aot=True"
APP = re.compile(r"^(?P<ts>\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z) \[(?P<level>[A-Z]+)\] \[(?P<channel>[^\]]+)\] (?P<text>.*)$")
# The older app-log shape: "… [INFO] engine: aot=True"
LEGACY = re.compile(r"^(?P<ts>\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z) \[(?P<level>[A-Z]+)\] (?P<channel>[A-Za-z-]+): (?P<text>.*)$")
# The diagnostics log's own lines: "… INFO diag: diagnostics started: …" (and mirrored app lines keep their brackets).
DIAG = re.compile(r"^(?P<ts>\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z) (?P<level>[A-Z]+) (?P<channel>[A-Za-z_-]+): (?P<text>.*)$")
BOOT = re.compile(r"^(?P<ts>\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z) (?:\[[A-Z]+\] )?(?:\[boot\] )?(?P<text>.*)$")

LAUNCH = re.compile(r"launch=(started|failed|not-available)\b")
SESSION = re.compile(r"\bsession=([A-Za-z0-9_.:-]+)")
ATTEMPT = re.compile(r"\battempt=(\d+)\b")
ENTRY = "godotsharp_game_main_init"
STAGE = re.compile(r"\bstage=([a-z-]+)\b")
PERF_TOKEN = re.compile(r"\b([a-z][a-z0-9_]*)=([-0-9.]+)")

CHECKPOINTS = ["script-load", "text-decode", "texture-load", "font-resolve", "draw", "audio-start"]

# Thresholds, from PERF-BUDGET-2026-12-02.md §3/§5/§7 (conservative profile).
MEM_CEILING_MB = 4400.0
FRAME_P95_MS = 16.7
TEX_P95_MS = 60.0


class Line:
    __slots__ = ("file", "number", "ts", "channel", "text", "session")

    def __init__(self, file: str, number: int, ts: str, channel: str, text: str) -> None:
        self.file = file
        self.number = number
        self.ts = ts
        self.channel = channel
        self.text = text
        match = SESSION.search(text)
        self.session = match.group(1) if match else None

    @property
    def where(self) -> str:
        return f"{self.file}:{self.number}"


def parse_file(path: Path, label: str) -> list[Line]:
    lines: list[Line] = []
    try:
        handle = path.open(encoding="utf-8", errors="replace")
    except OSError:
        return lines
    with handle:
        for number, raw in enumerate(handle, 1):
            text = raw.rstrip("\n")
            match = APP.match(text) or LEGACY.match(text) or DIAG.match(text)
            if match:
                lines.append(Line(label, number, match.group("ts"), match.group("channel"), match.group("text")))
                continue
            boot = BOOT.match(text)
            if boot:
                lines.append(Line(label, number, boot.group("ts"), "boot", boot.group("text")))
    return lines


def collect(directory: Path) -> tuple[list[Line], dict[str, str]]:
    lines: list[Line] = []
    extras: dict[str, str] = {}
    for name in ("ome-ios.log", "log-0001.txt", "log-0002.txt", "log-0003.txt", "boot.log"):
        path = directory / name
        if path.is_file():
            lines.extend(parse_file(path, name))
    diagnostics = directory / "Diagnostics"
    if diagnostics.is_dir():
        for path in sorted(diagnostics.glob("log-*.txt")):
            lines.extend(parse_file(path, f"Diagnostics/{path.name}"))
        for name in ("build.txt", "scene.txt", "crash.txt"):
            candidate = diagnostics / name
            if candidate.is_file():
                extras[name] = candidate.read_text(encoding="utf-8", errors="replace").strip()
    for name in ("build.txt", "scene.txt"):
        candidate = directory / name
        if candidate.is_file():
            extras[name] = candidate.read_text(encoding="utf-8", errors="replace").strip()

    # A merged view in time order: an older session's lines must not look newer just because of the file they sit in.
    lines.sort(key=lambda line: (line.ts, line.file, line.number))
    return lines, extras


class Report:
    def __init__(self) -> None:
        self.rows: list[tuple[str, str, str]] = []   # verdict, item, observed
        self.notes: list[str] = []

    def check(self, item: str, verdict: str, observed: str) -> None:
        self.rows.append((verdict, item, observed))

    def failed(self) -> list[tuple[str, str, str]]:
        return [row for row in self.rows if row[0] == "FAIL"]

    def print_table(self) -> None:
        if not self.rows:
            print("(no checks ran: the folder held no parsable log lines)")
            return
        width = max(len(item) for _, item, _ in self.rows)
        for verdict, item, observed in self.rows:
            print(f"{verdict:<4}  {item:<{width}}  {observed}")


def triage(directory: Path, verbose: bool) -> tuple[Report, str, str, int]:
    lines, extras = collect(directory)
    report = Report()
    if not lines:
        return report, "日志目录里没有任何可解析的行。", "确认拉的是 ome-ios.log / boot.log，不是控制台截图。", 2

    engine = [line for line in lines if line.channel == "engine"]
    launches = []
    for line in engine:
        match = LAUNCH.search(line.text)
        if not match:
            continue
        attempt = ATTEMPT.search(line.text)
        launches.append((line, match.group(1), int(attempt.group(1)) if attempt else -1))
    aot = [line for line in engine if re.search(r"\baot=(True|False)\b", line.text) and "launch=" not in line.text]
    main_entered = [line for line in engine if "main=entered" in line.text]
    perf = [line for line in lines if line.channel == "perf" and "mem_peak_mb=" in line.text]
    diag_started = [line for line in lines if line.channel == "diag" and "diagnostics started" in line.text]
    checkpoints = [line for line in lines if line.channel == "prologue" and "checkpoint=" in line.text]
    first_text = [line for line in lines if line.channel == "prologue" and "first-text " in line.text]
    no_game = [line for line in lines if line.channel == "startup" and "no-game" in line.text]
    jump = [line for line in lines if line.channel == "prologue" and "jump target=" in line.text]
    texture = [line for line in lines if line.channel == "prologue" and "texture-global value=" in line.text]
    boot_lines = [line for line in lines if line.channel == "boot"]
    stages = [line for line in boot_lines if STAGE.search(line.text)]

    last_launch = launches[-1] if launches else None
    naive_started = any(state == "started" for _, state, _ in launches)
    newest_session = last_launch[0].session if last_launch and last_launch[0].session else None
    if newest_session is None and main_entered:
        newest_session = main_entered[-1].session

    # 1. the process is an AOT one
    if not aot:
        report.check("process.aot", "N/A", "no aot= line")
    else:
        value = "True" in aot[-1].text
        report.check("process.aot", "PASS" if value else "FAIL", f"aot={value} ({aot[-1].where})")

    # 2. the engine image exists and exports Godot's entry point — the launcher only says "started" when it checked that.
    if last_launch is None:
        report.check("engine.image.export", "N/A", "no launch= line")
    else:
        line, state, attempt = last_launch
        proves = state == "started" and f"entry={ENTRY}" in line.text
        observed = f"last launch {state} (attempt={attempt}, {line.where})"
        report.check("engine.image.export", "PASS" if proves else "FAIL",
                     observed if proves else observed + ": no " + ENTRY + " evidence")

    # 3. boot.log's last marker: the entry began and reached the app's own code, or died inside it.
    if not stages:
        report.check("boot.main-ready", "N/A", "no boot.log stage= marker")
    else:
        last = stages[-1]
        stage = STAGE.search(last.text).group(1)
        report.check("boot.main-ready", "PASS" if stage == "main-ready" else "FAIL",
                     f"last stage={stage} session={last.session} ({last.where})")

    # 4. the newest attempt, not any attempt
    if last_launch is None:
        report.check("launch.newest", "N/A", "no launch= line")
    else:
        line, state, attempt = last_launch
        verdict = "PASS" if state == "started" else "FAIL"
        observed = f"attempt={attempt} session={line.session} status={state} ({line.where})"
        if state != "started" and naive_started:
            observed += "; an older attempt did start (naive grep would say PASS)"
            report.notes.append("older-session-masks-newer")
        report.check("launch.newest", verdict, observed)

    # 5. sessions agree: the launch that started is the boot that entered Main
    if last_launch is None or not main_entered:
        report.check("session.consistent", "N/A", "no launch=/main=entered pair")
    else:
        launch_session = last_launch[0].session
        main_session = main_entered[-1].session
        same = launch_session is not None and launch_session == main_session
        report.check("session.consistent", "PASS" if same else "FAIL",
                     f"launch={launch_session} main=entered={main_session}")

    # 6. the diagnostics package started
    report.check("diag.started", "PASS" if diag_started else "N/A",
                 f"{len(diag_started)} line(s)" if diag_started else "no diag: diagnostics started line")

    # 7. the prologue's six beats
    newest_checkpoints: dict[str, tuple[bool, str]] = {}
    for line in checkpoints:
        if newest_session is not None and line.session not in (None, newest_session):
            continue
        match = re.search(r"checkpoint=([a-z-]+) (ok|fail) detail=(.*)$", line.text)
        if match:
            newest_checkpoints[match.group(1)] = (match.group(2) == "ok", match.group(3))
    if not checkpoints:
        report.check("prologue.checkpoints", "N/A", "no prologue checkpoint line")
        first_failed_checkpoint = None
    else:
        first_failed_checkpoint = None
        for name in CHECKPOINTS:
            result = newest_checkpoints.get(name)
            if result is None:
                report.check(f"prologue.{name}", "FAIL", "not reported")
                first_failed_checkpoint = first_failed_checkpoint or name
            elif not result[0]:
                report.check(f"prologue.{name}", "FAIL", result[1])
                first_failed_checkpoint = first_failed_checkpoint or name
            else:
                report.check(f"prologue.{name}", "PASS", result[1])

    # 7b. the first sentence: proof that the AGE script ran, not just that the engine started
    if first_text:
        match = re.search(r"chars=(\d+)", first_text[-1].text)
        chars = int(match.group(1)) if match else 0
        report.check("prologue.first-text", "PASS" if chars > 0 else "FAIL",
                     f"chars={chars} ({first_text[-1].where})")
    elif verdicts_started(report):
        report.check("prologue.first-text", "FAIL", "engine started but no first-text line")
    else:
        report.check("prologue.first-text", "N/A", "engine not started")

    # 8. the three budget numbers of the newest perf line
    if not perf:
        report.check("perf.line", "N/A", "no [perf] line")
        perf_verdicts: list[tuple[str, bool]] = []
    else:
        values = {token: float(value) for token, value in PERF_TOKEN.findall(perf[-1].text)}
        perf_verdicts = []
        for item, token, ceiling in (
            ("perf.mem_peak", "mem_peak_mb", MEM_CEILING_MB),
            ("perf.frame_p95", "frame_p95_ms", FRAME_P95_MS),
            ("perf.tex_p95", "tex_p95_ms", TEX_P95_MS),
        ):
            if token not in values:
                report.check(item, "N/A", f"{token} absent")
                continue
            actual = values[token]
            ok = actual <= ceiling
            perf_verdicts.append((item, ok))
            report.check(item, "PASS" if ok else "FAIL", f"{actual:g} (ceiling {ceiling:g})")
        report.check("perf.line", "PASS", f"session parsed ({perf[-1].where})")

    # 9. the two prologue facts, when the shell reported them
    report.check("prologue.jump", "PASS" if jump else "N/A",
                 jump[-1].text if jump else "no jump target= line")
    report.check("prologue.texture", "PASS" if texture else "N/A",
                 texture[-1].text if texture else "no texture-global value= line")

    # 10. the diagnostics package's identity files, for a bug report
    report.check("diag.build.txt", "PASS" if "build.txt" in extras else "N/A",
                 extras.get("build.txt", "absent").splitlines()[0] if "build.txt" in extras else "absent")
    if "scene.txt" in extras:
        last_scene = extras["scene.txt"].splitlines()[-1] if extras["scene.txt"] else ""
        report.check("diag.scene.txt", "PASS", last_scene)
    else:
        report.check("diag.scene.txt", "N/A", "absent")

    # --- the sentence and the next step --------------------------------------------------------------
    last_launch_text = last_launch[0].text if last_launch is not None else ""
    conclusion, next_step = conclude(report, extras, bool(aot and "False" in aot[-1].text),
                                     naive_started, last_launch is not None, first_failed_checkpoint,
                                     perf_verdicts if perf else [], bool(diag_started), last_launch_text,
                                     bool(no_game))
    if verbose:
        print(f"# parsed {len(lines)} line(s) from {len({line.file for line in lines})} file(s)")
    return report, conclusion, next_step, (0 if not report.failed() else 1)


def verdicts_started(report: Report) -> bool:
    for verdict, item, _ in report.rows:
        if item == "launch.newest":
            return verdict == "PASS"
    return False


def conclude(report: Report, extras: dict[str, str], is_managed: bool, naive_started: bool,
             has_launch: bool, first_failed_checkpoint: str | None,
             perf_verdicts: list[tuple[str, bool]], diag_started: bool,
             last_launch_text: str = "", no_game: bool = False) -> tuple[str, str]:
    verdicts = {item: verdict for verdict, item, _ in report.rows}
    observed = {item: text for _, item, text in report.rows}

    if verdicts.get("boot.main-ready") == "FAIL":
        return ("引擎入口开始了但没走到 Main（boot.log 停在 engine-entry-enter）。",
                "拉崩溃日志/诊断包 crash.txt；入口内的异常属引擎初始化（@移植运行时 跟进）。")

    if "older-session-masks-newer" in report.notes:
        return ("旧会话成功掩盖了新会话的失败：最后一次 attempt 没有起来，naive grep 会误判 PASS。",
                "看最后一次 launch= 的 message/detail；旧日志里的 started 不作数。")

    if verdicts.get("launch.newest") == "FAIL" and "入口符号" in last_launch_text:
        return ("假绿：aot=True 但镜像里没有 godotsharp_game_main_init，这个包里的不是可用引擎。",
                "构建侧：订正导出链（D-023 的 publish 命令），不要以 aot=True 判过。")

    if no_game:
        return ("没有游戏数据：停在引导页（这是正常首启，不是崩溃）。",
                "把数据平铺放到日志里 expected= 指出的目录；放好后重开应用即可。")

    if not has_launch:
        return ("日志里没有 launch= 行：玩家还没点过游戏，或启动桥没注册。",
                "点一次游戏再拉日志；若仍无该行，看 IosHost.Start 是否执行（boot.log 的 stage=）。")

    launch_verdict = verdicts.get("launch.newest")
    if launch_verdict == "FAIL":
        if "not-available" in last_launch_text:
            return ("引擎没进壳：进程是 AOT 但包里没有可用引擎镜像（aot=True 不算数）。",
                    "构建侧：按 D-023 的命令发布并把 OME.framework/OME 内嵌进包（tools/ios/verify-engine-shell.py 应全 PASS）。")
        return (f"引擎启动失败：{last_launch_text}",
                "看该行 message/detail；镜像在但缺入口符号属构建链问题（@移植构建）。")

    if verdicts.get("engine.image.export") == "FAIL":
        return ("假绿：aot=True 但没有引擎镜像/入口符号的证据，绿字不能算。",
                "用 tools/ios/verify-engine-shell.py 对包复核；这属构建（引擎没进壳）。")

    if verdicts.get("process.aot") == "FAIL" or is_managed:
        return ("进程不是 AOT 镜像：iOS 包被托管宿主跑起来了。", "检查发布/导出链（PublishAot 与内嵌 xcframework）。")

    if first_failed_checkpoint is not None:
        return (f"引擎已起来，但序章卡在 {first_failed_checkpoint}。",
                f"看 frames/NNNN 与该拍的 detail；{first_failed_checkpoint} 由对应一侧（文本/字体=前端，纹理=前端+媒体，音频=媒体）跟进。")

    over = [item for item, ok in perf_verdicts if not ok]
    if over:
        return ("引擎已起来，序章 6 拍全过；但性能超预算：" + ", ".join(over) + "。",
                "看 [perf] 行；内存按 PERF-BUDGET 保守档调，帧/纹理超限先查解码是否在播放中同步做（@移植前端）。")

    if not diag_started:
        return ("引擎已起来，序章 6 拍全过；但诊断包没启动（导出会缺 frames/）。",
                "看 IosHost.Start 里 DiagnosticsSession.Create/Start；属运行时。")

    return ("引擎已起来，序章 6 拍全过，性能在预算内。",
            "可以把诊断包与 build.txt/scene.txt 一起提交；需要时用 BUG-REPORT.md 模板。")


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Triage a pulled iOS log folder.")
    parser.add_argument("--dir", required=True, type=Path, help="the folder with ome-ios.log / boot.log / log-*.txt")
    parser.add_argument("--verbose", action="store_true", help="also print how many lines were parsed")
    args = parser.parse_args(argv)

    if not args.dir.is_dir():
        print(f"error: {args.dir} is not a directory", file=sys.stderr)
        return 2

    report, conclusion, next_step, code = triage(args.dir, args.verbose)
    report.print_table()
    print()
    print(f"conclusion: {conclusion}")
    print(f"next:       {next_step}")
    return code


if __name__ == "__main__":
    sys.exit(main())
