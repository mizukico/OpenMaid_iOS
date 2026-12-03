#!/usr/bin/env python3
"""Tests for tools/ios/triage-logs.py: four device situations it has to get right.

Each test builds a small log folder — the shapes the app really writes — and checks the table, the sentence and the exit
code. The second one is the important one: a log where an older launch started the engine and the newest one failed must
NOT pass, however many `launch=started` lines the naive reading finds.

    python3 tools/ios/tests/test_triage_logs.py
"""

from __future__ import annotations

import contextlib
import importlib.util
import io
import tempfile
import unittest
from pathlib import Path

TOOLS = Path(__file__).resolve().parent.parent
sys_spec = importlib.util.spec_from_file_location("triage_logs", TOOLS / "triage-logs.py")
triage = importlib.util.module_from_spec(sys_spec)
assert sys_spec.loader is not None
sys_spec.loader.exec_module(triage)

SESSION_OLD = "20261202T120001Z"
SESSION_NEW = "20261202T122000Z"

STARTUP = """2026-12-02T12:00:01.000Z [INFO] [layout] layout=LiveContainer
2026-12-02T12:00:01.100Z [INFO] [engine] NativeAOT engine: no JIT, code loaded from the embedded library
2026-12-02T12:00:01.101Z [INFO] [engine] aot=True
2026-12-02T12:00:01.102Z [INFO] [engine] runtime=.NET 10.0.0 (Arm64)
2026-12-02T12:00:01.103Z [INFO] [engine] entry=godotsharp_game_main_init
2026-12-02T12:00:01.104Z [INFO] [engine] assembly-location=<none: code is in the native library>
2026-12-02T12:00:01.200Z [INFO] [diag] diagnostics started: root=<sandbox>/Documents/OpenMaidLogs/Diagnostics
"""

STARTED = (
    "launch=started session={session} attempt=1 "
    "message=引擎已启动：aot=True runtime=.NET 10.0.0 (Arm64) entry=godotsharp_game_main_init "
    "assembly=loaded root=arterial root=/games/arterial"
)

CHECKPOINTS = """2026-12-02T12:05:00.100Z [INFO] [prologue] session={session} checkpoint=script-load ok detail=SC0000.BIN
2026-12-02T12:05:00.200Z [INFO] [prologue] session={session} checkpoint=text-decode ok detail=135 strings
2026-12-02T12:05:00.300Z [INFO] [prologue] session={session} checkpoint=texture-load ok detail=SO020A.AGF
2026-12-02T12:05:00.400Z [INFO] [prologue] session={session} checkpoint=font-resolve ok detail=PingFang SC
2026-12-02T12:05:00.500Z [INFO] [prologue] session={session} checkpoint=draw ok detail=first frame
2026-12-02T12:05:00.600Z [INFO] [prologue] session={session} checkpoint=audio-start ok detail=bgm
2026-12-02T12:05:00.700Z [INFO] [prologue] session={session} first-text script=SC0000.BIN opcode=0xff7 at=0x37410 chars=14 sentence="……令人压抑的风在呼啸着。" documented-first ok
"""

PERF = """2026-12-02T12:06:00.000Z [INFO] [perf] mem_peak_mb=2900.0 frame_p95_ms=12.5 decode_p95_ms=5.5 tex_p50_ms=38.0 tex_p95_ms=55.0 frames=120 decodes=40 textures=9 mem_budget_mb=4400 verdict=ok res_used_mb=12 res_budget_mb=256 res_entries=3 res_hits=5 res_misses=2 res_hit_rate=0.714 res_evictions=0 res_refused=0
"""

BOOT_OK = """2026-12-02T12:00:00.500Z [INFO] [boot] stage=engine-entry-enter session={old}
2026-12-02T12:00:01.301Z [INFO] [boot] stage=main-ready session={old}
2026-12-02T12:20:00.500Z [INFO] [boot] stage=engine-entry-enter session={new}
2026-12-02T12:20:01.301Z [INFO] [boot] stage=main-ready session={new}
"""


def write_logs(directory: Path, app_log: str, boot_log: str | None = None,
               diagnostics: dict[str, str] | None = None) -> Path:
    (directory / "ome-ios.log").write_text(app_log, encoding="utf-8")
    if boot_log is not None:
        (directory / "boot.log").write_text(boot_log, encoding="utf-8")
    if diagnostics:
        folder = directory / "Diagnostics"
        folder.mkdir(exist_ok=True)
        for name, text in diagnostics.items():
            (folder / name).write_text(text, encoding="utf-8")
    return directory


class TriageTests(unittest.TestCase):
    def run_triage(self, directory: Path) -> tuple[int, str]:
        captured = io.StringIO()
        with contextlib.redirect_stdout(captured):
            code = triage.main(["--dir", str(directory)])
        return code, captured.getvalue()

    def test_a_healthy_device_run_passes_every_item(self) -> None:
        with tempfile.TemporaryDirectory() as raw:
            directory = write_logs(
                Path(raw),
                STARTUP
                + f"2026-12-02T12:00:01.301Z [INFO] [engine] main=entered session={SESSION_OLD}\n"
                + f"2026-12-02T12:05:00.000Z [INFO] [engine] {STARTED.format(session=SESSION_OLD)}\n"
                + CHECKPOINTS.format(session=SESSION_OLD)
                + PERF,
                BOOT_OK.format(old=SESSION_OLD, new=SESSION_NEW),
                {"build.txt": "build=20261205-1a2b3c4+ci@2026-12-05T04:10:22Z\ndata=SYS4438/v2.00\n",
                 "scene.txt": "2026-12-05T04:12:01Z scene=SC3050 mode=adv chapter=3 script=$3$SC3050.BIN\n"},
            )

            code, output = self.run_triage(directory)

            self.assertEqual(0, code, output)
            self.assertNotIn("FAIL", output)
            self.assertIn("引擎已起来，序章 6 拍全过", output)
            self.assertIn("PASS  process.aot", output)
            self.assertIn("PASS  engine.image.export", output)
            self.assertIn("PASS  boot.main-ready", output)
            self.assertIn("PASS  prologue.font-resolve", output)
            self.assertIn("build=20261205-1a2b3c4", output)
            self.assertIn("scene=SC3050", output)

    def test_an_older_session_must_not_certify_a_newer_failure(self) -> None:
        with tempfile.TemporaryDirectory() as raw:
            directory = write_logs(
                Path(raw),
                STARTUP
                + f"2026-12-02T12:00:01.301Z [INFO] [engine] main=entered session={SESSION_OLD}\n"
                + f"2026-12-02T12:05:00.000Z [INFO] [engine] {STARTED.format(session=SESSION_OLD)}\n"
                # second boot, same file, and it fails
                + "2026-12-02T12:20:00.101Z [INFO] [engine] aot=True\n"
                + f"2026-12-02T12:20:01.301Z [INFO] [engine] main=entered session={SESSION_NEW}\n"
                + f"2026-12-02T12:20:06.000Z [WARNING] [engine] launch=failed session={SESSION_NEW} attempt=1 "
                  "message=引擎启动失败：游戏目录不存在：/games/arterial detail=DirectoryNotFound root=/games/arterial\n",
                BOOT_OK.format(old=SESSION_OLD, new=SESSION_NEW),
            )

            code, output = self.run_triage(directory)

            self.assertEqual(1, code, output)
            self.assertIn("FAIL  launch.newest", output)
            self.assertIn("older attempt did start (naive grep would say PASS)", output)
            self.assertIn("旧会话成功掩盖了新会话的失败", output)

    def test_an_aot_process_without_the_entry_symbol_is_the_false_green(self) -> None:
        with tempfile.TemporaryDirectory() as raw:
            directory = write_logs(
                Path(raw),
                STARTUP
                + f"2026-12-02T12:00:01.301Z [INFO] [engine] main=entered session={SESSION_OLD}\n"
                + f"2026-12-02T12:05:00.000Z [WARNING] [engine] launch=failed session={SESSION_OLD} attempt=1 "
                  "message=引擎启动失败：引擎镜像存在但没有入口符号 godotsharp_game_main_init，这个包里的不是可用的引擎 "
                  "detail=/app/Frameworks/OME.framework/OME root=/games/arterial\n",
                BOOT_OK.format(old=SESSION_OLD, new=SESSION_NEW),
            )

            code, output = self.run_triage(directory)

            self.assertEqual(1, code, output)
            self.assertIn("PASS  process.aot", output)
            self.assertIn("FAIL  engine.image.export", output)
            self.assertIn("假绿", output)

    def test_a_missing_fourth_beat_points_at_font_resolve(self) -> None:
        with tempfile.TemporaryDirectory() as raw:
            checkpoints = "\n".join(
                line for line in CHECKPOINTS.format(session=SESSION_OLD).splitlines()
                if "font-resolve" not in line)
            directory = write_logs(
                Path(raw),
                STARTUP
                + f"2026-12-02T12:00:01.301Z [INFO] [engine] main=entered session={SESSION_OLD}\n"
                + f"2026-12-02T12:05:00.000Z [INFO] [engine] {STARTED.format(session=SESSION_OLD)}\n"
                + checkpoints + "\n"
                + PERF,
                BOOT_OK.format(old=SESSION_OLD, new=SESSION_NEW),
            )

            code, output = self.run_triage(directory)

            self.assertEqual(1, code, output)
            self.assertIn("FAIL  prologue.font-resolve", output)
            self.assertIn("not reported", output)
            self.assertIn("序章卡在 font-resolve", output)
            self.assertIn("引擎已起来", output)

    def test_a_jump_line_without_the_from_field_is_not_a_failure(self) -> None:
        # W135: the shell can only see the script entry, so the line is "jump target=SC0000.BIN" with no from=/id=.
        with tempfile.TemporaryDirectory() as raw:
            directory = write_logs(
                Path(raw),
                STARTUP
                + f"2026-12-02T12:00:01.301Z [INFO] [engine] main=entered session={SESSION_OLD}\n"
                + f"2026-12-02T12:05:00.000Z [INFO] [engine] {STARTED.format(session=SESSION_OLD)}\n"
                + f"2026-12-02T12:05:00.050Z [INFO] [prologue] session={SESSION_OLD} jump target=SC0000.BIN\n"
                + CHECKPOINTS.format(session=SESSION_OLD) + PERF,
                BOOT_OK.format(old=SESSION_OLD, new=SESSION_NEW),
            )

            code, output = self.run_triage(directory)

            self.assertEqual(0, code, output)
            self.assertIn("PASS  prologue.jump", output)
            self.assertIn("target=SC0000.BIN", output)

    def test_a_perf_budget_overrun_is_reported_not_hidden(self) -> None:
        with tempfile.TemporaryDirectory() as raw:
            over = PERF.replace("mem_peak_mb=2900.0", "mem_peak_mb=4700.0").replace(
                "frame_p95_ms=12.5", "frame_p95_ms=21.0")
            directory = write_logs(
                Path(raw),
                STARTUP
                + f"2026-12-02T12:00:01.301Z [INFO] [engine] main=entered session={SESSION_OLD}\n"
                + f"2026-12-02T12:05:00.000Z [INFO] [engine] {STARTED.format(session=SESSION_OLD)}\n"
                + CHECKPOINTS.format(session=SESSION_OLD) + over,
                BOOT_OK.format(old=SESSION_OLD, new=SESSION_NEW),
            )

            code, output = self.run_triage(directory)

            self.assertEqual(1, code, output)
            self.assertIn("FAIL  perf.mem_peak", output)
            self.assertIn("FAIL  perf.frame_p95", output)
            self.assertIn("性能超预算", output)

    def test_an_entry_that_died_inside_the_engine_is_named(self) -> None:
        with tempfile.TemporaryDirectory() as raw:
            boot = (f"2026-12-02T12:00:00.500Z [INFO] [boot] stage=engine-entry-enter session={SESSION_OLD}\n")
            directory = write_logs(
                Path(raw),
                f"2026-12-02T12:00:00.600Z [INFO] [engine] aot=True\n"
                + f"2026-12-02T12:00:01.301Z [INFO] [engine] main=entered session={SESSION_OLD}\n",
                boot,
            )

            code, output = self.run_triage(directory)

            self.assertEqual(1, code, output)
            self.assertIn("FAIL  boot.main-ready", output)
            self.assertIn("没走到 Main", output)

    def test_an_empty_folder_says_there_is_no_evidence(self) -> None:
        with tempfile.TemporaryDirectory() as raw:
            code, output = self.run_triage(Path(raw))

            self.assertEqual(2, code)
            self.assertIn("没有任何可解析的行", output)


if __name__ == "__main__":
    unittest.main(verbosity=2)
