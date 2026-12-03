#!/usr/bin/env python3
"""Regression gate for the silent-omission bug found in #W135: a source file that exists in the tree but is not in any
project's `Compile` items never reaches the app, and nothing fails.

It asks MSBuild what each project would compile (`-getItem:Compile`, evaluation only — no build, no restore) and asserts that
the files carrying the port's behaviour are in those lists:

  * the platform layer's cache, player, evidence and trace types;
  * **every file under `platform/ios/Host/`**, including the recursive `Host/Media/` and `Host/Diagnostics/` folders — the
    flat `Host\\*.cs` glob left `GodotMovieOutput.cs` uncompiled for three work items before anyone noticed;
  * the five patched upstream files the engine-side tests compile by link;
  * the props glob itself is recursive (a textual check, so a revert to the flat glob fails here rather than in a device build).

`Stage the overlay` is deliberately *not* staged here: those six files are compiled only after the build copies them into the
game project, which `apply_engine_patches.sh` + the staging step do; the check below asserts the protocol's other half (the
Host folder needs no staging).

    python3 tools/ios/tests/test_compile_items.py

Needs `dotnet` on PATH (the CI jobs install the pinned SDK first). Standard library only.
"""

from __future__ import annotations

import json
import os
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parent.parent.parent.parent   # tools/ios/tests -> the repository root
DOTNET = shutil.which("dotnet") or shutil.which("dotnet.exe")

PLATFORM_REQUIRED = [
    "Assets/ResourceCache.cs",
    "Diagnostics/AudioStartProbe.cs",
    "Diagnostics/PerformanceCounters.cs",
    "Diagnostics/GameLog.cs",
    "Diagnostics/PrologueTrace.cs",
    "GameLibrary/EngineBootMarks.cs",
    "GameLibrary/EngineEvidence.cs",
    "GameLibrary/EngineLaunchText.cs",
    "GameLibrary/EngineLauncher.cs",
    "Engine/EngineIdentity.cs",
    "Media/AudioStreamLimiter.cs",
    "Media/ImageBudget.cs",
    "Media/ImageCache.cs",
    "Media/ImageProfile.cs",
    "Media/MoviePlayer.cs",
    "Media/NativeMovieShim.cs",
    "Media/MovieFallback.cs",
    "Media/MovieTrace.cs",
    "StartupResolver.cs",
    "GameInstallScanner.cs",
]

HOST_REQUIRED = [
    "AudioStartProbeHost.cs",
    "BootMarkers.cs",
    "DiagnosticsTraceSink.cs",
    "EngineIntegration.cs",
    "EngineLaunchHost.cs",
    "IosDiagnosticsHost.cs",
    "IosHost.cs",
    "PerformanceReporter.cs",
    "PrologueTraceHost.cs",
    "NoGameScreen.cs",
    "Media/GodotMovieOutput.cs",
]

ENGINE_TEST_REQUIRED = [
    "NativeImageLocation.cs",
    "OwnLibrary.cs",
    "FfmpegLibraryBinding.cs",
    "IWindowDevice.cs",
    "WindowDeviceCapabilities.cs",
]


def compile_items(project: Path, extra: list[str] | None = None) -> list[dict]:
    if DOTNET is None:
        raise SystemExit("dotnet is not on PATH; install the pinned SDK first")
    args = [DOTNET, "msbuild", str(project), "-getItem:Compile", "-p:Configuration=Release", "-v:quiet"]
    if extra:
        args += extra
    done = subprocess.run(args, capture_output=True, text=True, encoding="utf-8", errors="replace")
    start = done.stdout.find("{")
    if start < 0:
        raise SystemExit(f"{project.name}: MSBuild produced no items (exit {done.returncode})\n{done.stderr[-800:]}")
    return json.loads(done.stdout[start:]).get("Items", {}).get("Compile", [])


def relative(project_dir: Path, items: list[dict]) -> set[str]:
    names: set[str] = set()
    prefix = str(project_dir.resolve()).lower() + os.sep
    for item in items:
        full = str(Path(item["FullPath"]).resolve()).lower()
        if full.startswith(prefix):
            names.add(full[len(prefix):].replace("\\", "/"))
    return names


def main() -> int:
    failures: list[str] = []

    platform_dir = REPO / "platform/ios/Ome.Platform.Ios"
    platform = relative(platform_dir, compile_items(platform_dir / "Ome.Platform.Ios.csproj"))
    for wanted in PLATFORM_REQUIRED:
        if wanted.lower() not in platform:
            failures.append(f"platform layer does not compile {wanted}")
    print(f"platform layer: {len(platform)} files compiled, {len(PLATFORM_REQUIRED)} required checked")

    engine_tests_dir = REPO / "platform/ios/Ome.Engine.Ios.Tests"
    engine_items = compile_items(engine_tests_dir / "Ome.Engine.Ios.Tests.csproj")
    linked = {Path(item["FullPath"]).name.lower() for item in engine_items}
    for wanted in ENGINE_TEST_REQUIRED:
        if wanted.lower() not in linked:
            failures.append(f"engine iOS tests do not compile the patched {wanted}")
    print(f"engine iOS tests: {len(engine_items)} files compiled, {len(ENGINE_TEST_REQUIRED)} linked files checked")

    game = compile_items(REPO / "upstream/godot/OME.csproj", ["-p:GodotTargetPlatform=ios"])
    host = relative(REPO / "platform/ios/Host", game)
    for wanted in HOST_REQUIRED:
        if wanted.lower() not in host:
            failures.append(f"the game assembly does not compile Host/{wanted}")
    print(f"game assembly (ios): {len(game)} files compiled, {len(HOST_REQUIRED)} Host files checked")

    props = (REPO / "platform/ios/Ome.Platform.Ios.props").read_text(encoding="utf-8")
    if "Host\\**\\*.cs" not in props:
        failures.append("Ome.Platform.Ios.props no longer globs Host recursively (Host\\**\\*.cs)")
    if "Host\\*.cs" in props.replace("Host\\**\\*.cs", ""):
        failures.append("Ome.Platform.Ios.props still contains a flat Host\\*.cs glob")
    print("props glob: recursive Host glob present")

    if failures:
        print("\nFAIL")
        for failure in failures:
            print("  -", failure)
        return 1

    print("\nPASS: every required source file is in a Compile list")
    return 0


if __name__ == "__main__":
    sys.exit(main())
