#!/usr/bin/env python3
"""Renders the OpenMaid icon SVGs to the three preview sizes with the local Chrome (headless, no window).

Usage: py -3 render-icons.py [--chrome <path>]
Writes <variant>_1024.png / _180.png / _60.png next to the SVGs and prints one line per file, with the
white-pixel share so "it rendered" is a number and not a look.
"""

from __future__ import annotations

import argparse
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

ICONS = Path(__file__).resolve().parent
SIZES = (1024, 180, 60)
VARIANTS = {
    "A": "icon-A-badge.svg",
    "B": "icon-B-spread.svg",
    "C": "icon-C-faint.svg",
}

CHROME_CANDIDATES = (
    Path(r"C:\Program Files\Google\Chrome\Application\chrome.exe"),
    Path(r"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe"),
)


def find_chrome(explicit: str | None) -> Path | None:
    if explicit:
        candidate = Path(explicit)
        return candidate if candidate.is_file() else None
    for candidate in CHROME_CANDIDATES:
        if candidate.is_file():
            return candidate
    which = shutil.which("chrome") or shutil.which("google-chrome")
    return Path(which) if which else None


def page(svg: str, size: int) -> str:
    """An HTML page whose top-left corner is exactly the icon at ``size`` px.

    The SVG's own ``width``/``height`` are replaced rather than styled: Chrome clamps a small headless window on this
    host, and a styled 100vw then laid the icon out at the clamped width — the 180 px screenshot came out as the empty
    top-left corner of a larger render. Pinned pixels and an overflow-hidden body cannot drift with the window.
    """
    scaled = svg.replace('width="1024" height="1024"', f'width="{size}" height="{size}"', 1)
    return (
        "<!doctype html><html><head><meta charset=\"utf-8\">"
        f"<style>html,body{{margin:0;padding:0;background:transparent;overflow:hidden;"
        f"width:{size}px;height:{size}px}}"
        f"svg{{display:block;width:{size}px;height:{size}px}}</style></head><body>"
        + scaled
        + "</body></html>"
    )


def render(chrome: Path, svg_text: str, size: int, target: Path) -> None:
    with tempfile.TemporaryDirectory(prefix="ome-icon-") as folder:
        page_path = Path(folder) / "page.html"
        page_path.write_text(page(svg_text, size), encoding="utf-8")
        arguments = [
            str(chrome), "--headless=new", "--disable-gpu", "--hide-scrollbars",
            "--force-device-scale-factor=1",
            "--default-background-color=00000000",
            f"--window-size={size},{size}",
            f"--screenshot={target}",
            page_path.as_uri(),
        ]
        completed = subprocess.run(arguments, capture_output=True, text=True, timeout=120)
        if not target.is_file():
            raise RuntimeError(f"chrome produced no screenshot for {target.name}: {completed.stderr[-400:]}")


def white_share(path: Path) -> float:
    """The share of opaque pixels that are near-white: proof the O and the wings actually drew."""
    try:
        from PIL import Image
    except ImportError:
        return -1.0

    image = Image.open(path).convert("RGBA")
    pixels = list(image.getdata())
    opaque = [p for p in pixels if p[3] > 32]
    if not opaque:
        return 0.0
    white = sum(1 for p in opaque if p[0] > 200 and p[1] > 200 and p[2] > 200)
    return white / len(opaque)


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--chrome", default=None)
    arguments = parser.parse_args()

    chrome = find_chrome(arguments.chrome)
    if chrome is None:
        print("error: no Chrome found (pass --chrome <path>); Godot fallback not needed on this host", file=sys.stderr)
        return 2
    print(f"chrome: {chrome}")

    failures = 0
    for variant, name in VARIANTS.items():
        source = ICONS / name
        svg_text = source.read_text(encoding="utf-8")
        for size in SIZES:
            target = ICONS / f"{variant}_{size}.png"
            try:
                render(chrome, svg_text, size, target)
            except Exception as error:  # noqa: BLE001 - report, keep the summary honest
                print(f"FAIL {target.name}: {error}", file=sys.stderr)
                failures += 1
                continue
            share = white_share(target)
            print(f"{target.name} {target.stat().st_size} B bytes, white share {share:.3f}"
                  if share >= 0 else f"{target.name} {target.stat().st_size} B bytes")
    return 0 if failures == 0 else 1


if __name__ == "__main__":
    raise SystemExit(main())
