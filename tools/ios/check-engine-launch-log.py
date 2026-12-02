#!/usr/bin/env python3
"""Reads the app log the way a device report should: the NEWEST attempt in the NEWEST session decides.

The app log is `ome-ios.log`, written with FileMode.Append under a stable name, so it accumulates across launches:
every boot appends its `aot=` lines, every tap on a game appends one `launch=` line, and every boot appends
`main=entered`. A rule like

    grep '[engine] aot=True' && grep '[engine] launch=started'

is therefore satisfied by a file in which an older session started the engine and the newest one failed. That is what
this tool exists to catch: it answers for the last attempt only.

Strict reading, all of which must hold:

  1. there is at least one `launch=` line, and the LAST one says `launch=started`;
  2. an `aot=` line exists and precedes that last launch (the engine was in the process that attempted it);
  3. that launch's `session=` equals the session of the last `main=entered` line, and `main=entered` precedes it
     (the engine entry completed in the same boot);
  4. with `--boot-log`, the last `stage=` marker in it is `stage=main-ready` for that same session
     (a boot whose entry began and never reached the app's own code is `stage=engine-entry-enter` alone).

Exit codes: 0 strict PASS, 1 strict FAIL, 2 no evidence at all (no launch= and no aot=).

    python3 tools/ios/check-engine-launch-log.py --log ome-ios.log
    python3 tools/ios/check-engine-launch-log.py --log ome-ios.log --boot-log boot.log --verbose

Read-only; no third-party packages.
"""

from __future__ import annotations

import argparse
import re
import sys

# 2026-12-02T12:00:00.123Z [INFO] [engine] launch=started session=... attempt=1 ...
LINE_BRACKETED = re.compile(
    r"^(?P<ts>\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z) \[(?P<level>[A-Z]+)\] \[(?P<channel>[^\]]+)\] (?P<text>.*)$")
# The older shape, "<level> channel: text", is still accepted so an older log can be checked.
LINE_COLON = re.compile(
    r"^(?P<ts>\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z) \[(?P<level>[A-Z]+)\] (?P<channel>[A-Za-z-]+): (?P<text>.*)$")

LAUNCH = re.compile(r"launch=(started|failed|not-available)\b")
SESSION = re.compile(r"\bsession=([A-Za-z0-9_.:-]+)")
ATTEMPT = re.compile(r"\battempt=(\d+)\b")
AOT_TRUE = re.compile(r"\baot=True\b")
STAGE = re.compile(r"\bstage=([a-z-]+)\b")


def read_lines(path: str, verbose: bool) -> list[tuple[int, str, str, str]]:
    parsed: list[tuple[int, str, str, str]] = []
    with open(path, encoding="utf-8", errors="replace") as handle:
        for number, raw in enumerate(handle, 1):
            text = raw.rstrip("\n")
            match = LINE_BRACKETED.match(text) or LINE_COLON.match(text)
            if match:
                parsed.append((number, match.group("ts"), match.group("channel"), match.group("text")))
            elif verbose:
                print("  (unparsed line %d: %r)" % (number, text[:120]))
    return parsed


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Strict reader for the engine-launch evidence in the app log.")
    parser.add_argument("--log", required=True, help="ome-ios.log from the device")
    parser.add_argument("--boot-log", help="boot.log next to it (stage markers), when collected")
    parser.add_argument("--verbose", action="store_true", help="show unparsed lines")
    args = parser.parse_args(argv)

    lines = read_lines(args.log, args.verbose)
    engine = [(number, ts, text) for number, ts, channel, text in lines if channel == "engine"]

    # Startup lines only: a launch message also quotes aot=True, and counting it would let one attempt satisfy its own
    # "the engine was in the process" precondition.
    aot = [(number, text) for number, _, text in engine
           if AOT_TRUE.search(text) and "launch=" not in text]
    main_entered = [(number, text, SESSION.search(text)) for number, _, text in engine if "main=entered" in text]
    launches = []
    for number, _, text in engine:
        match = LAUNCH.search(text)
        if not match:
            continue
        try:
            attempt = int(ATTEMPT.search(text).group(1))
        except (AttributeError, TypeError):
            attempt = -1
        launches.append((number, match.group(1), SESSION.search(text), attempt))

    print("log %s" % args.log)
    print("  aot=True lines   : %d %s" % (len(aot), [f"line {n}" for n, _ in aot[:4]]))
    print("  main=entered     : %d %s" % (len(main_entered),
                                          [f"line {n} session={m.group(1) if m else '<none>'}" for n, _, m in main_entered[:4]]))
    print("  launch= attempts : %d %s" % (len(launches),
                                          [f"line {n} {state} attempt={a}" for n, state, _, a in launches]))

    naive = bool(aot) and any(state == "started" for _, state, _, _ in launches)
    print("\nnaive (any aot=True and any launch=started): %s" % ("PASS" if naive else "FAIL"))

    reasons: list[str] = []
    if not launches:
        reasons.append("no launch= line at all")
        strict = False
    else:
        number, state, session, attempt = launches[-1]
        strict = True
        if state != "started":
            strict = False
            reasons.append("last launch (line %d) is %s, not started" % (number, state))
        if not aot:
            strict = False
            reasons.append("no aot=True line before it")
        elif aot[-1][0] > number:
            strict = False
            reasons.append("an aot= line (line %d) is newer than the last launch" % aot[-1][0])
        if attempt < 1:
            strict = False
            reasons.append("the last launch has no attempt= number, so 'the last one' is ambiguous")
        if not main_entered:
            strict = False
            reasons.append("no main=entered line, so the engine entry's completion is unproven")
        else:
            main_number, _, main_session = main_entered[-1]
            wants = session.group(1) if session else None
            got = main_session.group(1) if main_session else None
            if wants is None:
                strict = False
                reasons.append("the last launch has no session= id")
            elif wants != got:
                strict = False
                reasons.append("last launch session=%s but last main=entered session=%s" % (wants, got))
            elif main_number > number:
                strict = False
                reasons.append("main=entered (line %d) is newer than the last launch (line %d)" % (main_number, number))

    if args.boot_log:
        mark_line, mark_stage, mark_session = None, None, None
        with open(args.boot_log, encoding="utf-8", errors="replace") as handle:
            for number, raw in enumerate(handle, 1):
                match = STAGE.search(raw)
                if match:
                    session = SESSION.search(raw)
                    mark_line, mark_stage = number, match.group(1)
                    mark_session = session.group(1) if session else None
        print("boot.log last stage: %s (line %s, session=%s)" % (mark_stage or "<none>", mark_line, mark_session))
        wants = launches[-1][2].group(1) if launches and launches[-1][2] else None
        if mark_stage != "main-ready":
            strict = False
            reasons.append("boot.log's last stage is %s, not main-ready (the entry began and never reached Main)"
                           % (mark_stage or "<none>"))
        elif wants is not None and mark_session != wants:
            strict = False
            reasons.append("boot.log's main-ready session=%s but the last launch session=%s" % (mark_session, wants))

    print("strict (newest attempt, newest session): %s" % ("PASS" if strict else "FAIL"))
    for reason in reasons:
        print("  - %s" % reason)
    if naive and not strict:
        print("\nThe naive rule passes on a log whose newest attempt did not start the engine.")
    return 0 if strict else (1 if launches or aot else 2)


if __name__ == "__main__":
    sys.exit(main())
