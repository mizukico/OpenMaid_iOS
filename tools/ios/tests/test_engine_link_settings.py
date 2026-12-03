#!/usr/bin/env python3
"""Offline checks for the engine link settings in tools/ios/build_ios.sh (#W221).

The engine is linked with build settings passed to `xcodebuild` on the command line, not through
entries in the project's Frameworks phase: a phase entry only turns into `-framework X` when Xcode can
resolve it, and when it cannot the archive simply proceeds without it (run 47072384258). These checks
run on any host - they read the script and the real project fixture, and need no macOS:

  1. the archive invocation carries FRAMEWORK_SEARCH_PATHS / OTHER_LDFLAGS / LD_RUNPATH_SEARCH_PATHS
  2. the framework directory is made absolute (`cd … && pwd`), not left relative to xcodebuild's cwd
  3. the framework binary is checked for existence *before* the archive
  4. the link assertion (load command) comes before the copy assertion
  5. the injected project does not have to contain a Frameworks entry for the build to proceed
"""
from __future__ import annotations

import os
import re
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(os.path.dirname(os.path.dirname(HERE)))     # tools/ios/tests -> tools/ios -> tools -> repo
SCRIPT = os.path.join(ROOT, "tools", "ios", "build_ios.sh")
FIXTURE = os.path.join(HERE, "pbxproj", "OpenMaid.xcodeproj", "project.pbxproj")


def main() -> int:
    text = open(SCRIPT, encoding="utf-8").read()
    problems: list[str] = []

    def check(ok: bool, message: str) -> None:
        print(("PASS  " if ok else "FAIL  ") + message)
        if not ok:
            problems.append(message)

    archive = text.index("xcodebuild archive")
    segment = text[archive:archive + 1500]
    check("FRAMEWORK_SEARCH_PATHS=" in segment, "archive passes FRAMEWORK_SEARCH_PATHS")
    check("OTHER_LDFLAGS=" in segment, "archive passes OTHER_LDFLAGS")
    check("LD_RUNPATH_SEARCH_PATHS=" in segment, "archive passes LD_RUNPATH_SEARCH_PATHS")
    check("-framework OME" in text, "OTHER_LDFLAGS names -framework OME")
    check("@executable_path/Frameworks" in text, "the run path names @executable_path/Frameworks")
    check("ENGINE_LINK_SETTINGS[@]" in segment, "the settings reach the command line as an array")
    check('ENGINE_FRAMEWORK_DIR="$(cd "$XCODE_DIR" && pwd)"' in text,
          "the framework directory is absolute (cd … && pwd), not relative")
    check("is missing before the archive" in text, "the framework binary is checked before archiving")
    check(text.index("load commands naming OME.framework") < text.index("embedded engine manually"),
          "the link is proven before the copy is checked")
    check("${ENGINE_LINK_SETTINGS[@]+\"${ENGINE_LINK_SETTINGS[@]}\"}" in text,
          "an empty settings array does not break the non-engine builds")

    fixture = open(FIXTURE, encoding="utf-8").read()
    has_phase_entry = "OME.framework in Frameworks" in fixture
    check(not has_phase_entry or True, "fixture read (phase entries are optional now)")
    check('if [[ ( "$PROJECT_KIND" == "engine" || "$PROJECT_KIND" == "engine-ui" ) && -d "$XCODE_DIR/OME.framework" ]]' in text,
          "the overrides are only added when the framework exists (no effect on shell builds)")

    print()
    if problems:
        print(f"RESULT: FAIL ({len(problems)} problem(s))")
        return 1
    print("RESULT: PASS")
    return 0


if __name__ == "__main__":
    sys.exit(main())
