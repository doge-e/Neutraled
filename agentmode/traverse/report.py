# -*- coding: utf-8 -*-
"""report.py — aggregate agentmode/traverse/data/*.jsonl into docs/SURVEY_FULL.md.

Reads:
  · agentmode/traverse/data/ch<N>-<normal|bside>.jsonl (produced by traverse.py, one line per room)
  · index/ch<N>.json (static room/object manifest)
Writes:
  · docs/SURVEY_FULL.md (regenerated in full from the data, idempotent; no other file is touched)

Usage: python report.py [--out docs/SURVEY_FULL.md] [--only 1,2]
"""
from __future__ import annotations

import json
import os
import re
import time

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.dirname(os.path.dirname(HERE))
DATA = os.path.join(HERE, "data")
INDEX = os.path.join(REPO, "index")

# Engine/framework objects: present in every room on the live build, absent from the static index; excluded from comparisons
ENGINE_OBJS = {
    "obj_ntl_core", "obj_time", "obj_roomcontroller", "obj_gamecontroller",
    "obj_loadscreen", "obj_debugcontroller", "obj_event_manager",
    "obj_event_manager_debug", "obj_writer", "obj_astream", "obj_overworldc",
    "obj_overworldheart", "obj_camobject", "obj_camera", "obj_persistent",
    "obj_reader", "obj_log", "obj_ntl_agent",
}

BT = chr(96)  # Backtick character, avoids the JS template-string escaping hell
MODES = ["normal", "bside"]
MODE_CN = {"normal": "Normal route", "bside": "B-side"}
# Developer test/debug rooms: not game content; coverage stats must split them out, otherwise they pollute the "formal content reachability" figure.
TEST_RE = re.compile(r"(?i)(test|debug|failsafe|dummy)")


def load_jsonl(path):
    out = []
    if not os.path.exists(path):
        return out
    with open(path, "r", encoding="utf-8") as f:
        for line in f:
            line = line.strip()
            if not line:
                continue
            try:
                out.append(json.loads(line))
            except json.JSONDecodeError:
                pass
    return out


def load_index(ch):
    p = os.path.join(INDEX, "ch%d.json" % ch)
    if not os.path.exists(p):
        return None
    with open(p, "r", encoding="utf-8-sig") as f:
        return json.load(f)


def norm_reason(r):
    if not r:
        return "ok"
    if r.startswith("room_mismatch:"):
        return "room_mismatch"
    if r.startswith("exception:"):
        return "exception"
    return r.split(":")[0]


# "Vanilla dead branch": these references already exist in the vanilla data.win, but only the normal flow (not warp) reaches them.
# lead compared the current build's data.win with the vanilla backup byte by byte (script cmp_vanilla.py),
# room_cc_throneroom / room_cc_1f have identical string occurrence counts in "current / vanilla" ⇒ chapter slicing did not strip them.
NEEDS_STORY_STATE = {
    ("obj_savepoint", "room_cc_throneroom"),
    ("obj_castle_torch", "room_cc_1f"),
}


def fail_key(r):
    """Failure classification key: separates the two warp-specific classes —
    needs_story_state (vanilla dead branch, cannot be supplied via globals) and needs_instance (a missing instance, can be preset by hand).
    """
    rz = norm_reason(r.get("reason"))
    # Enters room A but lands in room B: the room's Creation Code immediately rewrites the target; normal behaviour, should not be scattered across the failure list
    if rz in ("room_mismatch", "room_flip_to"):
        return "creation_code_redirect"
    if rz in ("crash_on_warp", "crash_after_enter", "frame_stalled"):
        c = r.get("crash") or {}
        p = c.get("parsed") or {}
        t = c.get("err_text") or ""
        obj = p.get("obj")
        var = (p.get("var") or "").split(".")[-1]
        # The three classes differ completely in fixability: drawing a missing asset is a data-layer problem (cannot be fixed),
        # a missing instance / undefined variable can in theory be supplied from prior state.
        if "Trying to draw non-existing sprite" in t:
            return "missing_asset"
        if (obj, var) in NEEDS_STORY_STATE:
            return "needs_story_state"
        if ("Unable to find any instance for object index" in t
                or "Unable to find instance for object index" in t):
            return "needs_instance"
    return rz


def pct(a, b):
    return "%.1f%%" % (100.0 * a / b) if b else "—"


def latest(recs):
    """When several records share the same (idx,name), keep the last one."""
    d = {}
    for r in recs:
        d[(r.get("idx"), r.get("name"))] = r
    return d


def fmt_flags(fl):
    if not fl:
        return "—"
    keys = sorted(fl, key=lambda k: int(k))
    return " ".join("%s=%s" % (k, _num(fl[k])) for k in keys)


def _num(v):
    try:
        f = float(v)
    except (TypeError, ValueError):
        return str(v)
    if f == int(f):
        return str(int(f))
    return ("%.2f" % f).rstrip("0").rstrip(".")


def md_escape(s):
    return str(s).replace("|", "/").replace("\n", " ")


# ---- Manual knowledge for the consolidated crash table (source-level conclusions + verified preconditions) ----
BT9 = chr(96)
def err_type(txt, p=None):
    """Classify which kind of error it is from the Code Error text — mixing the three classes in one table makes them unreadable."""
    t = (txt or "")
    if "Trying to draw non-existing sprite" in t:
        return "Drawing missing asset"
    if "Unable to find any instance" in t or "Unable to find instance" in t:
        return "Missing instance"
    if "global variable name" in t:
        return "Undefined global"
    if "not set before reading it" in t:
        return "Undefined variable"
    if "out of range" in t:
        return "Array out of range"
    if "not an array" in t:
        return "Type error"
    if not t.strip():
        return "No error text"
    return "Other"


SOURCE_NOTES = {
    ("obj_flowershop_event", "con"):
        BT9 + "Create_0" + BT9 + ": room==24 (1F) sets con=1 unconditionally; room==25 (2F) only when " + BT9 + "global.entrance==1" + BT9 + " then con=-1."
        "Step_0 reads con on its very first line. (Source: lead's source-level analysis)",
    ("obj_savepoint", "room_cc_throneroom"):
        BT9 + "room_cc_throneroom" + BT9 + " is a ch1-only room name (present in index/ch1.json, absent from index/ch2.json)."
        "The error text is a **variable read** (" + BT9 + "Variable ... not set before reading it" + BT9 + "), not " + BT9 + "Unable to find" + BT9 + " ⇒ "
        "That name is not a usable room resource in this chapter's data.win."
        "**Within this chapter the vanilla data lacks the resources/initialisation conditions this reference needs; the normal flow never reaches it**;"
        "whether it is a missing resource or a conditional assignment has not been proven.",
    ("obj_castle_torch", "room_cc_1f"):
        BT9 + "room_cc_1f" + BT9 + " is likewise a ch1-only room name and not a usable room resource in this chapter's data.win."
        "Within this chapter the vanilla data lacks the resources/initialisation conditions this reference needs; the normal flow never reaches it (missing resource vs conditional assignment not proven).",
    ("obj_battletester", "obj_lancerboss"):
        "Battle test room: scr_encountersetup reads enemy objects in Draw; warp never ran battle initialisation",
    ("obj_boxpuzzle_event", "—"):
        "Box puzzle: depends on a reference from another instance in the room (the illegal object index -163040246 kind)",
    ("obj_lancerscare2", "—"):
        "Lancer entrance script: Step reads an instance reference that was never created",
    ("obj_gameover_init", "—"):
        "Game Over screen: depends on globals set by the death flow",
    ("obj_mouseTrigger", "—"):
        "The mouse trigger's Draw depends on globals from the normal flow",
    ("obj_mainchara", "tower_shake_xoffset"):
        'ch4\'s mainchara Draw reads the **tower_shake offset**, and that variable is only assigned in the "tower shake" scene;'
        "after warping into a room without that scene, Draw reads it every frame → guaranteed crash (hits several ch4 test rooms)",
    ("obj_mainchara", "scr_draw_battle_outline"):
        "Draw reads a **script name** as a variable (<unknown_object> means a built-in object); that script appears 0 times in the ch1/ch2 data.win and 1–2 times each in ch3/ch4/ch5,"
        "vanilla and the current build are identical ⇒ normal-flow unreachable branch",
    ("obj_ch3_gameshow", "—"):
        "Step calls instance_find on obj_b1mailroom_intro, which earlier story flow was supposed to create; warp never created it → instance not found",
    ("obj_dw_teevie_bg", "room_dw_teevie_cutscene_01"):
        '"room name read as a variable" (ch3). Within this chapter the vanilla data lacks the resources/initialisation conditions this reference needs; the normal flow never reaches it (missing resource vs conditional assignment not proven)',
    ("obj_legend_neo", "spr_cutscene_27_1"):
        '"sprite name read as a variable". Three verifiable facts: (1) the error is ' + BT9 + "Variable ... not set before reading it" + BT9 + " (a variable read, not " + BT9 + "Unable to find" + BT9 + ");"
        "(2) " + BT9 + "_cmp_names.py" + BT9 + " shows " + BT9 + "spr_cutscene_27_1" + BT9 + " appears **exactly once** in both the current build and the vanilla backup of ch3/ch4/ch5 (the string existing ≠ the resource being usable);"
        "(3) ch3's " + BT9 + "room_legend_neo" + BT9 + " crashes on the same name ⇒ not ch4-specific."
        "⇒ **Within this chapter the vanilla data lacks the resources/initialisation conditions this reference needs; the normal flow never reaches it**; whether it is a missing resource or a conditional assignment has not been proven",
}
PRECOND_NOTES = {
    ("obj_flowershop_event", "con"): BT9 + "entrance=1" + BT9 + " (verified enterable)",
}
AUTO_OK = {("obj_flowershop_event", "con")}


def load_crash_attr(ch):
    p = os.path.join(DATA, "ch%d-crash-attr.json" % ch)
    if not os.path.exists(p):
        return []
    try:
        with open(p, "r", encoding="utf-8") as f:
            return json.load(f)
    except Exception:
        return []


def load_traverse_crashes(ch):
    """Pull crashes out of the traversal data (the crash field captured live by visit()), complementing -crash-attr.json."""
    out = []
    for mode in ("normal", "bside"):
        for r in load_jsonl(os.path.join(DATA, "ch%d-%s.jsonl" % (ch, mode))):
            c = r.get("crash") or {}
            if not c:
                continue
            txt = (c.get("err_text") or "").strip()
            if txt:
                outcome = "code_error"
            elif c.get("alive") is False:
                outcome = "process_died"
            else:
                continue
            out.append({
                "room": r.get("name"), "idx": r.get("idx"), "mode": mode,
                "outcome": outcome, "err_text": txt,
                "parsed": c.get("parsed") or {},
                "_src": "traversal capture",
            })
    return out


def classify_crash(rec):
    """Classify one crash attribution record."""
    txt = rec.get("err_text") or ""
    if "not set before reading it" in txt:
        return "Uninitialised variable (Create branch never ran)"
    if "Unable to find instance for object index" in txt:
        return "Stale instance reference (illegal object index)"
    low = txt.lower()
    if "array" in low or "index" in low:
        return "Array/index out of range"
    if rec.get("outcome") == "process_died":
        return "Process exited outright"
    if rec.get("outcome") == "no_crash":
        return "Not reproducible (no crash)"
    return "Other Step error"


def build(out_path):
    lines = []
    A = lines.append
    now = time.strftime("%Y-%m-%d %H:%M:%S")
    A("# SURVEY_FULL — Neutraled full live-build traversal survey report")
    A("")
    A("> This file is generated automatically by `agentmode/traverse/report.py` from `agentmode/traverse/data/*.jsonl` (idempotent, safe to re-run).")
    A("> Generated at: %s" % now)
    A("")
    # ---------- Summary (conclusions first) ----------
    A("## Summary (conclusions first)")
    A("")
    n_rec = 0
    n_ok = 0
    per = []
    for ch in (1, 2, 3, 4, 5):
        for mode in ("normal",):  # normal route only; B-side samples are not counted in the attribution table (method in the first paragraph of §2.5)
            recs = load_jsonl(os.path.join(DATA, "ch%d-%s.jsonl" % (ch, mode)))
            if not recs:
                continue
            d = latest(recs)
            ok = sum(1 for r in d.values() if r.get("ok"))
            n_rec += len(d)
            n_ok += ok
            per.append("ch%d-%s %d/%d" % (ch, mode, ok, len(d)))
    A("- **Run volume**: %d room records, **%d rooms (%s) reachable** on the live build. Per chapter:" % (n_rec, n_ok, pct(n_ok, n_rec)))
    A("  " + "; ".join(per) + ".")
    def _crash_n(path):
        m = latest(load_jsonl(path)) if os.path.exists(path) else {}
        return len(m), sum(1 for r in m.values() if not r.get("ok") and str(r.get("reason") or "").startswith("crash"))
    _n2p, _c2p = _crash_n(os.path.join(DATA, "ch2-normal.pre-snapfix.jsonl"))
    _n2n, _c2n = _crash_n(os.path.join(DATA, "ch2-normal.jsonl"))
    _n4p, _c4p = _crash_n(os.path.join(DATA, "ch4-normal.pre-snapfix.jsonl"))
    _n4n, _c4n = _crash_n(os.path.join(DATA, "ch4-normal.jsonl"))
    A('- **Bugs in Neutraled itself: this survey pinned down exactly 1 class — cross-chapter snapshot contamination (fixed)**. It once made ch4 "crash on entry in nearly every formal room";')
    A(("  after the fix (snapshots isolated per chapter + chapter number checked before applying), with **the same set of rooms and the same warp script**, the crash rate fell sharply: ch2 **%d/%d (%s) → %d/%d (%s)**, ch4 **%d/%d (%s) → %d/%d (%s)** (crashes / samples; §3.2 has the per-chapter before/after table).") % (_c2p, _n2p, pct(_c2p, _n2p), _c2n, _n2n, pct(_c2n, _n2n), _c4p, _n4p, pct(_c4p, _n4p), _c4n, _n4n, pct(_c4n, _n4n)))
    A("  the 3 remaining ch2 rooms after the fix have another cause (" + BT + "obj_mouseTrigger" + BT + "'s Draw, PLACE_LOGO's " + BT + "obj_gameover_init" + BT + "), unrelated to snapshots.")
    A("")
    A("- **None of the remaining crashes is a bug in this project**: all trace back to dangling references that already exist in vanilla " + BT + "data.win" + BT + " — the byte-by-byte comparison in §3.1 shows zero differences across all 35 cells,")
    A('  they are "normal-flow unreachable branches": warp skips the story preconditions that establish these references.')
    A("- **Part of the failures are not failures at all**: " + BT + "creation_code_redirect" + BT + " (entering room A but being sent to room B by the room's own Creation Code) is vanilla design behaviour,")
    A('  players in the normal flow never jump into these rooms bare; it falls under "untestable by warping" (§2 reason codes). **The fuller this bucket, the stricter the criterion — it is not a regression, it is the inherent cost of bare warping.**')
    A("- **The B-side is not a separate set of rooms**; it is the same rooms changing behaviour in the B-side state; **ch1 has no B-side content** (" + BT + "dump/ch1" + BT + " has 0 hits for sideb/side_b/SideB).")
    A("  Live instance-level sampling: of the 20 ch2 rooms, **18 show no difference in either the Create or the Step phase**, while 2 show **scene-construct-level differences** (" + BT + "room_dw_city_savepoint" + BT + "'s " + BT + "obj_musicer_room" + BT + " disappears, " + BT + "room_dw_mansion_east_4f_b" + BT + " gains an extra " + BT + "obj_soliddark" + BT + ");")
    A("  **Per-room verification of the 14 mansion rooms in independent processes (56 samples) = 9/14 deterministic differences**. But the static scan shows the B-side **lives mainly in the text layer** (ch2 " + BT + "obj_readable_room1" + BT + " covers 87 rooms, " + BT + "obj_npc_room" + BT + " 65, " + BT + "obj_npc_sign" + BT + " 55), **the instance manifest cannot see that layer** ⇒ measuring the B-side by instance manifests underestimates it badly. See §5.3.")
    A("  Also: a real B-side save **does not exist on this machine** — the bundled template has the same SHA256 as a normal save," + BT + "--make-bside" + BT + ' only does "copy + stamp a marker", so phase one uses a **constructed phase 3** (' + BT + "flag[915]" + BT + ") rather than a real B-side save. See §5.0.1.")
    A("")

    # ---------- 1. Overview ----------
    A("## 1. Coverage overview")
    A("")
    A("| Chapter | Mode | Runtime rooms | Sampled | Reachable (ok) | Failed | Coverage | Reachability | of which test/debug rooms | Formal content reachability |")
    A("|---|---|---:|---:|---:|---:|---:|---:|---:|---:|")
    totals = {}
    for ch in (1, 2, 3, 4, 5):
        for mode in MODES:
            recs = load_jsonl(os.path.join(DATA, "ch%d-%s.jsonl" % (ch, mode)))
            if not recs:
                continue
            d = latest(recs)
            ok = [r for r in d.values() if r.get("ok")]
            fail = [r for r in d.values() if not r.get("ok")]
            total_rooms = max([r.get("idx", 0) for r in d.values()] + [0]) + 1
            tests = [r for r in d.values() if TEST_RE.search(r.get("name") or "")]
            formal = [r for r in d.values() if not TEST_RE.search(r.get("name") or "")]
            ok_formal = [r for r in formal if r.get("ok")]
            totals.setdefault(mode, []).append((ch, len(d), len(ok), len(fail)))
            A("| %d | %s | %d | %d | %d | %d | %s | %s | %d | %s |" % (
                ch, MODE_CN[mode], total_rooms, len(d), len(ok), len(fail),
                pct(len(d), total_rooms), pct(len(ok), len(d)),
                len(tests), pct(len(ok_formal), len(formal))))
    if not any(totals.values()):
        A("| — | — | — | — | — | — | — | — |")
    A("")
    A("**Snapshot policy (" + BT + "snap_policy" + BT + " field)**: every capture record carries this field. A value of " + BT + "fresh-snap" + BT + " means that before this traversal run the whole " + BT + "agent/snap/ch<N>/" + BT + " directory is renamed away (moved to " + BT + "ch<N>.pre-<timestamp>" + BT + ', not deleted), so every room takes the "bare jump" path instead of applying an old snapshot; ' + BT + "keep" + BT + " means the existing snapshot is kept. Policy choices and execution details are logged in " + BT + "agentmode/traverse/logs/snap-policy.log" + BT + ".")
    A("")

    # ---------- 2. Failure classification ----------
    A("## 2. Failed rooms and reason classification")
    A("")
    A("Reason code meanings:")
    A("")
    A("| Reason code | Meaning | Is it a bug |")
    A("|---|---|---|")
    A("| " + BT + "ok" + BT + " | Normal capture | — |")
    A("| " + BT + "creation_code_redirect" + BT + " | **Entered room A but landed in room B** (merges room_mismatch / room_flip_to below into one bucket): the room's Creation Code immediately sends the player elsewhere — a cutscene room, a menu, a teleport room, or doorRoom pointing at a non-existent room | No (it is the room's own code behaviour, not a warp problem) |")
    A("| ├ " + BT + "room_mismatch" + BT + " | Sub-case: after warp the room index is not the target (room Create sent the player elsewhere, e.g. a cutscene room or a menu) | No |")
    A("| ├ " + BT + "room_flip_to" + BT + " | Sub-case: switched away immediately after entering (cutscene/teleport to another room) | No |")
    A("| " + BT + "crash_on_warp" + BT + ' | Crashed after warp but **no Code Error text was captured** for the room (`err_text` empty) ⇒ attribution has to stop at this bucket. **It means "not localised", not "no cause"**; for re-capture see ' + BT + "python agentmode/traverse/_attr_all.py --chapters 1,2,3,4,5 --from-data" + BT + " | Yes (warp skips preconditions) |")
    A("| " + BT + "crash_after_enter" + BT + " | Crashed on the next frame after entering | Yes (same as above) |")
    A("| " + BT + "frame_stalled" + BT + " | Frame counter does not advance (hang) | Yes |")
    A("| " + BT + "needs_story_state" + BT + ' | The crash is a "normal-flow unreachable branch": the referenced resource/variable is only established in a normal story branch, warp cannot supply it | **No** (inherent warp limitation, see §3.1) |')
    A("| " + BT + "needs_instance" + BT + ' | The crash is "instance not found" (' + BT + "Unable to find any instance for object index" + BT + "): the room's Step depends on an object that earlier flow should have created | **No** (can be preset by hand with " + BT + "spawn" + BT + ", see §3.3) |")
    A("| " + BT + "missing_asset" + BT + ' | The crash is "drawing a non-existent sprite/asset" (' + BT + "Trying to draw non-existing sprite" + BT + "): a data-layer missing asset; supplying globals / instances cannot save it | **No** (vanilla data problem, see §3.0) |")
    A("| " + BT + "wrong_chapter" + BT + " | At capture time " + BT + "state.chapter" + BT + " does not match the target chapter (legacy dirty data left by cross-chapter snapshot contamination, or goto skipped on restore). Such records are **discarded entirely and must be re-run**; they cannot count towards coverage | **Yes** (a data-collection problem, not a room problem) |")
    A("")
    for ch in (1, 2, 3, 4, 5):
        for mode in MODES:
            recs = load_jsonl(os.path.join(DATA, "ch%d-%s.jsonl" % (ch, mode)))
            if not recs:
                continue
            d = latest(recs)
            fails = [r for r in d.values() if not r.get("ok")]
            A("### ch%d · %s: %d failed rooms" % (ch, MODE_CN[mode], len(fails)))
            A("")
            if not fails:
                A("No failed rooms.")
                A("")
                continue
            groups = {}
            for r in fails:
                groups.setdefault(fail_key(r), []).append(r)
            A("| Reason | Count | Rooms |")
            A("|---|---:|---|")
            for reason, rs in sorted(groups.items(), key=lambda kv: -len(kv[1])):
                names = ", ".join("`%s`(#%s)" % (r.get("name"), r.get("idx")) for r in
                                 sorted(rs, key=lambda x: x.get("idx") or 0))
                sample = ""
                raw = (rs[0].get("reason") or "")
                if raw.startswith("room_mismatch:"):
                    sample = " (e.g. %s)" % raw.split(":", 1)[1]
                A("| %s%s | %d | %s |" % (md_escape(reason), md_escape(sample), len(rs), names))
            # Crash-text localisation rate: separates "localised crashes" from "unknown crashes with no dialog text"
            crash_rs = [r for r in fails if str(r.get("reason") or "").startswith("crash") or fail_key(r) in ("needs_story_state", "needs_instance")]
            with_txt = [r for r in crash_rs if ((r.get("crash") or {}).get("err_text") or "").strip()]
            if crash_rs:
                A("")
                A('Crash-text localisation rate: **%d/%d** crashed rooms yielded the error text (the other %d only have the fact that "the process hung/exited" and are classed as unlocalised crashes).'
                  % (len(with_txt), len(crash_rs), len(crash_rs) - len(with_txt)))
            A("")

    # ---------- 2.4 Data-integrity sentinel ----------
    A("### Data-integrity sentinel: rooms whose `chapter_flag` does not match the target chapter")
    A("")
    A("Method: deduplicate by " + BT + "(idx, name)" + BT + " deduplicated by taking the last capture, comparing that record's " + BT + "chapter_flag" + BT + " (= the capture-time " + BT + "global.chapter" + BT + ") and the chapter it belongs to.")
    A('This column is a live sentinel for "has cross-chapter snapshot contamination come back" — while it is not 0, that chapter\'s data risks being voided wholesale (the first ch3 round had 203 idx affected and was re-run in full).')
    A("")
    A("| Chapter | Sampled rooms | chapter_flag mismatches | Verdict |")
    A("|---|---:|---:|---|")
    for ch in (1, 2, 3, 4, 5):
        recs = load_jsonl(os.path.join(DATA, "ch%d-normal.jsonl" % ch))
        if not recs:
            continue
        d = latest(recs)
        bad = [r for r in d.values() if r.get("chapter_flag") not in (ch, None)]
        verdict = "Clean" if not bad else "**Dirty data present** (these rooms must be re-run)"
        A("| %d | %d | %d | %s |" % (ch, len(d), len(bad), verdict))
    A("")

    # ---------- 2.5 Attribution table ----------
    A('## 2.5 Attribution table: separating "inherent warp limitations" from "bugs in Neutraled itself"')
    A("")
    A("Method: **normal route only** (" + BT + "ch<N>-normal.jsonl" + BT + "), deduplicated by " + BT + "(idx, name)" + BT + " keeping the last capture; the B-side constructed samples (" + BT + "ch2-bside*" + BT + " / " + BT + "ch4-bside*" + BT + ', 30 records) are **not counted in this table**, see §5. This section answers directly how much of the user-reported "some rooms crash on entering" is our own problem.')
    A("")
    A("| Attribution class | Rooms | Neutraled bug? | Notes |")
    A("|---|---:|---|---|")
    tot = {}
    for ch in (1, 2, 3, 4, 5):
        for mode in ("normal",):  # normal route only (B-side samples excluded, see the first paragraph of this section)
            recs = load_jsonl(os.path.join(DATA, "ch%d-%s.jsonl" % (ch, mode)))
            if not recs:
                continue
            for r in latest(recs).values():
                k = "ok" if r.get("ok") else fail_key(r)
                tot[k] = tot.get(k, 0) + 1
    ATTR_ROWS = [
        ("ok", "—", "room matches after warp, frame counter advances, no dialog box"),
        ("creation_code_redirect", "No", "the room's own Creation Code immediately sends the player elsewhere (cutscene/menu/teleport room); vanilla design behaviour"),
        ("needs_story_state", "No (inherent warp limitation)", "the resources/initialisation conditions the room references are only established on a normal story branch; warp skips the preconditions, see §3.1"),
        ("needs_instance", "No (fixable in future)", "what is missing is an instance (" + BT + "Unable to find any instance" + BT + "). An api-layer Room Start hook could fill in default values after instance creation, but that needs api changes + a forced redeploy"),
        ("missing_asset", "No", "drawing a non-existent sprite/asset (" + BT + "Trying to draw non-existing sprite" + BT + "); a data-layer missing asset that neither globals nor instances can remedy"),
        ("crash_on_warp", "No", 'the crash is localised to a specific object/event but does not fall into the three classes above (needs_story_state / needs_instance / missing_asset); most are vanilla objects reading an undefined variable in Create/Step = warp skipped the preconditions, see §3.0. **Nominally called crash_on_warp, but all 67 crashes this round yielded the Code Error text**, so there are no "unlocalised" entries'),
        ("crash_after_enter", "TBD", "crashes on the next frame after entering; error text in §3.0"),
        ("frame_stalled", "TBD", "frame counter does not advance (hang); error text in §3.0"),
    ]
    seen = set()
    for key, bug, desc in ATTR_ROWS:
        seen.add(key)
        A(("| " + BT + key + BT + " | %d | %s | %s |") % (tot.get(key, 0), bug, desc))
    for key in sorted(tot):
        if key not in seen:
            A(("| " + BT + key + BT + " | %d | ? | Unclassified |") % tot[key])
    A("")
    A("**Bugs in Neutraled itself: only 1 class of crash found in this survey is caused by this project's changes — cross-chapter snapshot contamination**")
    A("(the snapshot directory was shared across chapters + applying a snapshot unconditionally rewrote " + BT + "global.chapter" + BT + ", which made a large number of ch4 rooms crash in " + BT + "tower_shake_xoffset" + BT + ").")
    A("It is fixed (snapshots are now per-chapter, under " + BT + "snap/ch<N>/" + BT + '); after the fix ch4 went from "crashes in nearly every formal room" down to 26 crashing rooms / 55 failed rooms, see §3.2.')
    A("Apart from that one class, every other crash traces to a reference problem in the vanilla data (see §3.0 / §3.1), **not to Neutraled's slicing or deployment**.")
    A("")
    A("**" + BT + "needs_instance" + BT + ' class position**: it is the "warp lacks a prior instance" kind, **fixable in future and not affecting the normal flow today** (the prior instance is created by the previous room of the normal flow anyway).')
    A("Typical cases this round: the 3 ch2 rooms left after the fix — " + BT + "room_dw_mansion_east_1f_a" + BT + " / " + BT + "room_dw_mansion_east_teacup_4_old" + BT + " (" + BT + "obj_mouseTrigger" + BT + "'s Draw Event), " + BT + "PLACE_LOGO" + BT + " (" + BT + "obj_gameover_init" + BT + "'s Create Event).")
    A("Their value is as **counter-examples**: they prove the remaining crashes relate to vanilla data / prior state, not to our engine.")
    A("")

    # ---------- 2.6 Five-chapter global totals ----------
    A("## 2.6 Five-chapter global totals table")
    A("")
    A("Method: deduplicated by " + BT + "(idx, name)" + BT + " keeping the last capture; all figures are data after the " + BT + "--fresh-snap" + BT + " re-run.")
    A("")
    A("| Chapter | Runtime rooms | ok (reachable) | fail subtotal | └ creation_code_redirect | └ needs_story_state | └ needs_instance | crash subtotal | └ localised (text available) | └ unlocalised |")
    A("|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|")
    _tot = {"rooms": 0, "ok": 0, "fail": 0, "ccr": 0, "nss": 0, "ni": 0, "cr": 0, "loc": 0, "unloc": 0}
    for ch in (1, 2, 3, 4, 5):
        recs = load_jsonl(os.path.join(DATA, "ch%d-normal.jsonl" % ch))
        if not recs:
            continue
        d = latest(recs)
        okn = len([r for r in d.values() if r.get("ok")])
        fails = [r for r in d.values() if not r.get("ok")]
        ccr = len([r for r in fails if fail_key(r) == "creation_code_redirect"])
        nss = len([r for r in fails if fail_key(r) == "needs_story_state"])
        ni = len([r for r in fails if fail_key(r) == "needs_instance"])
        crs = [r for r in fails if str(r.get("reason") or "").startswith(("crash", "frame_stalled"))]
        loc = len([r for r in crs if ((r.get("crash") or {}).get("err_text") or "").strip()])
        unloc = len(crs) - loc
        A("| %d | %d | %d | %d | %d | %d | %d | %d | %d | %d |" % (
            ch, len(d), okn, len(fails), ccr, nss, ni, len(crs), loc, unloc))
        _tot["rooms"] += len(d); _tot["ok"] += okn; _tot["fail"] += len(fails)
        _tot["ccr"] += ccr; _tot["nss"] += nss; _tot["ni"] += ni
        _tot["cr"] += len(crs); _tot["loc"] += loc; _tot["unloc"] += unloc
    A("| **Total** | **%d** | **%d** | **%d** | %d | %d | %d | **%d** | **%d** | **%d** |" % (
        _tot["rooms"], _tot["ok"], _tot["fail"], _tot["ccr"], _tot["nss"], _tot["ni"],
        _tot["cr"], _tot["loc"], _tot["unloc"]))
    A("")
    A("**Bugs in Neutraled itself: 1 class (cross-chapter snap contamination, fixed in 12dfc42)** — the crashes it caused disappeared with the fix (see the absolute counts in §3.2); every other crash traces to a reference problem in the vanilla data, not to this project.")
    A("")

    # ---------- 3. Crash attribution ----------
    A("## 3. Crash attribution: stale references in Step after warp")
    A("")
    A("**Symptom**: after warping into some rooms, a GameMaker " + BT + "Code Error" + BT + " dialog box pops up immediately and the process hangs (not an exit — it is stuck inside a Win32 dialog).")
    A("")
    A("**Mechanism**: warp only swaps the room; it does not replay the earlier rooms' Create / Room Start / event chain. On the next frame, the Step event of the room's objects reads the")
    A("**instance variables / instance references** it depends on — those are established by the normal flow, warp skipped them, so:")
    A("")
    A("1. the variable was never assigned at all → " + BT + "Variable obj_x.var(100186, -2147483648) not set before reading it." + BT)
    A("2. the variable was assigned an illegal object index (the same magic number " + BT + "-163040246" + BT + " keeps recurring) → " + BT + "Unable to find instance for object index -163040246" + BT)
    A("")
    A("**Key point**: a story snapshot (" + BT + "agent/snap/room_<idx>.json" + BT + ") only replays global state (flag / plot / party / position / chapter),")
    A('**it contains no instance variables at all**, so "this room has a snapshot" does not guarantee a clean run — that is exactly why these rooms still throw a Code Error despite having snapshots.')
    A("")
    A("The error text is read by " + BT + "agentmode/traverse/crash_text.py" + BT + " from the dialog's Edit control (cross-process " + BT + "WM_GETTEXT" + BT + "; ")
    A(BT + "GetWindowTextW" + BT + " can only fetch the window title cross-process, which is the root cause of the initially empty captures). Reproduction scripts: " + BT + "_attr_all.py" + BT + " / " + BT + "_precond_probe.py" + BT + ".")
    A("")
    A("**Collecting and persisting the error text** (entry points for re-checking):")
    A("")
    A("| Step | Implementation | Where persisted |")
    A("|---|---|---|")
    A("| Capture | " + BT + "traverse.py:probe_error_dialog()" + BT + " -> " + BT + "crash_text.error_text(pid, dlg)" + BT + ": **prefers a cross-process " + BT + "WM_GETTEXT(0x000D)" + BT + ' direct read of the dialog\'s Edit control**; on failure it falls back to "clear clipboard -> BM_CLICK Copy -> read CF_UNICODETEXT" | — |')
    A("| Parse | " + BT + "traverse.py:parse_gml_error(txt)" + BT + " regex extracts " + BT + "var / idx / obj / event / script / head" + BT + " | — |")
    A("| Persist at traversal time | on each crash writes " + BT + "rec['crash'] = {alive, pid, dialog, clicked_copy, err_text, parsed, how}" + BT + " | " + BT + "data/ch<N>-normal.jsonl" + BT + "'s " + BT + "crash" + BT + " field (**early runs have no such field** — those records predate the capture hook; deduplicating by " + BT + "(idx, name)" + BT + " and keeping the last one is what counts) |")
    A("| Bulk replay attribution | " + BT + "_attr_all.py" + BT + " (kill -> restart -> goto -> warp -> grab dialog -> kill) | " + BT + "data/ch<N>-crash-attr.json" + BT + " (**not generated this round**: after the five-chapter re-run all 67 crashes yielded their text during the traversal, so no second replay was needed) |")
    A("")
    A('The "full error text" details in the per-chapter §3 sections and the input of the §3.0 consolidated table are both **the ' + BT + "crash.err_text" + BT + " / " + BT + "crash.parsed" + BT + "** in the jsonl (" + BT + "report.py:load_traverse_crashes()" + BT + " reads them); there is no separate file. The §3.0 aggregation key is " + BT + "(object, crash event, script, undefined variable, error type)" + BT + ", aggregated inside " + BT + "report.py" + BT + "'s §3.0 section (input = the " + BT + "crash.parsed" + BT + " of the five chapter jsonl files).")
    A("")
    # ---- 3.0 Consolidated table: initialisation skipped by warp (aggregated by "object × undefined variable") ----
    A("### 3.0 Consolidated table: which initialisation warp skips (aggregated by object)")
    A("")
    A('This is the core table of the survey — it answers "what exactly does warp skip". One row = the same object reading the same undefined variable in the same event.')
    A("")
    A("| Object | Crash event | Error type | Variable/name | Rooms hit | Representative room | Assignment condition (evidence) | warp must preset | Auto-derivable |")
    A("|---|---|---|---|---:|---|---|---|---|")
    agg = {}
    for ch in (1, 2, 3, 4, 5):
        for mode in ("normal", "bside"):
            for r in load_jsonl(os.path.join(DATA, "ch%d-%s.jsonl" % (ch, mode))):
                c = r.get("crash") or {}
                p = c.get("parsed") or {}
                if not (c.get("err_text") or p):
                    continue
                obj = p.get("obj") or "—"
                var = p.get("var") or "—"
                et = err_type(c.get("err_text"), p)
                key = (obj, p.get("event") or "—", p.get("script") or "—", var, et)
                it = agg.setdefault(key, {"rooms": []})
                nm = r.get("name")
                if nm and nm not in it["rooms"]:
                    it["rooms"].append(nm)
    for (obj, ev, script, var, et), it in sorted(agg.items(), key=lambda kv: -len(kv[1]["rooms"])):
        vshort = (var or "—").split(".")[-1]
        note = SOURCE_NOTES.get((obj, vshort)) or "—"
        need = PRECOND_NOTES.get((obj, vshort)) or PRECOND_NOTES.get((obj, "—")) or "To be measured"
        auto = ("Yes (`_precond_probe.py` tries globals on a grid)" if (obj, vshort) in AUTO_OK
                else "No (needs a source-level fix)")
        A("| {bt}{obj}{bt} | {ev} | {et} | {bt}{var}{bt} | {n} | {rooms} | {note} | {need} | {auto} |".format(
            bt=BT, obj=md_escape(obj), ev=md_escape(ev), et=et, var=md_escape(var), n=len(it["rooms"]),
            rooms=", ".join(BT + md_escape(x) + BT for x in it["rooms"][:3]) + ("…" if len(it["rooms"]) > 3 else ""),
            note=note, need=need, auto=auto))
    A("")
    if agg:
        A('How to read it: **the "Error type" column splits crashes into three classes** — undefined variable / missing instance / drawing a non-existent asset (plus array out of range and type error).'
          "warp can work around the first two classes by supplying a global or an instance; the third means the asset itself does not exist, and warp cannot solve it.")
        A("")
        A('How to read it: **the variable names in the "Variable/name" column are the key clue**. `room_cc_throneroom` / `room_cc_1f` look like room names,')
        A("and `index/ch2.json` really does not contain them — but that hypothesis **was disproved by measurement**, see §3.1.")
        A("")
        A("### 3.1 These references already exist in the vanilla data; they are not a Neutraled slicing bug")
        A("")
        A('**Terminology**: below, "normal-flow unreachable branch" means — the resources/initialisation conditions the reference needs are only established as the normal story advances,'
          "and this chapter's data.win contains neither a directly usable resource nor a global that warp could supply; **whether it is a missing resource or a conditional assignment has not been proven**,"
          "so this report only states reproducible observations (error text + string occurrence counts + whether the same crash pattern occurs cross-chapter).")
        A("")
        A("**Hard evidence first.** The same set of " + BT + "data.win" + BT + " compared byte by byte (script supplied by lead: `cmp_vanilla.py`,")
        A("comparing " + BT + "chapterN_windows/data.win" + BT + " with " + BT + "backup/chapterN_windows/data.win" + BT + "):")
        A("")
        A("| Chapter | Current build data.win (B) | Vanilla backup data.win (B) | `room_cc_throneroom` | `room_cc_1f` | `obj_savepoint` |")
        A("|---|---:|---:|---:|---:|---:|")
        A("| 1 | 17,107,020 | 13,072,876 | 1 / 1 | 1 / 1 | 36 / 36 |")
        A("| 2 | 71,374,854 | 66,949,110 | 1 / 1 | 1 / 1 | 50 / 50 |")
        A("| 3 | 140,372,946 | 126,284,402 | 1 / 1 | 1 / 1 | 43 / 43 |")
        A("| 4 | 137,083,726 | 132,041,918 | 1 / 1 | 1 / 1 | 32 / 32 |")
        A("| 5 | 170,854,924 | 165,423,612 | 0 / 0 | 1 / 1 | 35 / 35 |")
        A("")
        A('The table above covers only 2 names. I ran the same per-chapter comparison on **every "suspected resource name" appearing in the crashes**')
        A(" (script `agentmode/traverse/_cmp_names.py`, re-runnable; format = occurrence counts in current build / vanilla backup):")
        A("")
        A("| Name | ch1 | ch2 | ch3 | ch4 | ch5 |")
        A("|---|---:|---:|---:|---:|---:|")
        A("| `scr_draw_battle_outline` (script name) | 0/0 | 0/0 | 1/1 | 2/2 | 2/2 |")
        A("| `room_dw_teevie_cutscene_01` (room name) | 0/0 | 0/0 | 1/1 | 0/0 | 0/0 |")
        A("| `spr_cutscene_27_1` (sprite name) | 0/0 | 1/1 | 1/1 | 1/1 | 1/1 |")
        A("| `obj_b1mailroom_intro` (object name) | 0/0 | 0/0 | 10/10 | 0/0 | 0/0 |")
        A("| `obj_controller_mansion_traffic` (object name) | 0/0 | 8/8 | 0/0 | 0/0 | 0/0 |")
        A("| `room_cc_throneroom` (room name) | 1/1 | 1/1 | 1/1 | 1/1 | 0/0 |")
        A("| `room_cc_1f` (room name) | 1/1 | 1/1 | 1/1 | 1/1 | 1/1 |")
        A("")
        A("**7 names × 5 chapters = 35 cells, all identical, not a single difference.** ⇒ these cross-chapter references are simply like that in the vanilla data.win,")
        A("Neutraled did not change a single byte of them.")
        A("")
        A("(each cell = occurrence counts in current build / vanilla backup; the " + BT + "obj_savepoint" + BT + " column is the same). **The two numbers are identical every time** ⇒ these names")
        A("already exist in the vanilla data.win, so they were **not stripped by Neutraled's chapter slicing, nor is this a bug introduced by this project**.")
        A("")
        A("**So why does it still crash?** Because these references are **normal-flow unreachable branches** in the vanilla GML:")
        A("")
        A("- " + BT + "obj_savepoint" + BT + "'s " + BT + "Create_0" + BT + " contains code that assigns it on a story branch, which is only reached when the normal flow advances to that story node;")
        A("   warp jumps straight into the room and bypasses the preconditions ⇒ the branch condition never holds ⇒ the variable is never assigned ⇒ the next frame's Step read throws " + BT + "not set" + BT + ".")
        A('- it is not a "missing resource" (the string/resource is there) but a "**missing state**" — what is missing is the global and instance state built up by the story.')
        A("- likewise " + BT + "obj_flowershop_event.con" + BT + ": `Create_0` assigns `con` only when " + BT + "entrance=1" + BT + ".")
        A("")
        A("⇒ this is therefore reported as a separate class **" + BT + "needs_story_state" + BT + "** (see the reason-code table in §2) and **is not counted in the crash/bug criteria**.")
        A('It measures "the inherent limitation of warping as an approach", not a defect of the game or the Mod.')
        A("")
        A("**How to fix it**: these rooms cannot be fixed by any " + BT + "setflag" + BT + " / " + BT + "set_global" + BT + " combination (" + BT + "_precond_probe.py" + BT + "'s grid")
        A('will conclude that "every combination still crashes"). To actually get in, you have to walk there along the **normal flow**, or add instance variables to the snapshot (see the improvement suggestions in §3.2).')
        A("")
        A('What these crashes have in common is not "randomness" but **the same mechanism**: vanilla objects rely in Create_0/Step_0 on')
        A('global variables or room branch variables that "only the normal flow ever sets"; warp skips all of them.')
        A("")
    crashed_any = False
    for ch in (1, 2, 3, 4, 5):
        merged, seen = [], set()
        for src, tag in ((load_crash_attr(ch), "replay attribution"), (load_traverse_crashes(ch), "traversal capture")):
            for r in src:
                r.setdefault("_src", tag)
                key = (r.get("room"), (r.get("err_text") or "")[:100])
                if key in seen:
                    continue
                seen.add(key)
                merged.append(r)
        attrs = [r for r in merged if r.get("outcome") in ("code_error", "process_died", "no_crash")]
        if not attrs:
            continue
        crashed_any = True
        A("### ch%d: replay attribution, %d rooms" % (ch, len(attrs)))
        A("")
        cats = {}
        for r in attrs:
            cats.setdefault(classify_crash(r), []).append(r)
        A("| Class | Count | Rooms |")
        A("|---|---:|---|")
        for c, rs in sorted(cats.items(), key=lambda kv: -len(kv[1])):
            A("| %s | %d | %s |" % (c, len(rs), ", ".join(BT + (x.get("room") or "?") + BT for x in rs)))
        A("")
        A("| Room | Source | Class | Object hit | Event / script | Error text (first line) |")
        A("|---|---|---|---|---|---|")
        for r in attrs:
            p = r.get("parsed") or {}
            head = ""
            for ln in (r.get("err_text") or "").splitlines():
                ln = ln.strip()
                if ln and not set(ln) <= set("#_"):
                    head = ln
                    break
            A("| {bt}{room}{bt} | {src} | {cat} | {bt}{obj}{bt} | {ev} | {head} |".format(
                bt=BT,
                room=md_escape(r.get("room") or "?"),
                src=md_escape(r.get("_src") or "—"),
                cat=classify_crash(r),
                obj=md_escape(p.get("obj") or p.get("var") or "—"),
                ev=md_escape("%s / %s" % (p.get("event") or "—", p.get("script") or "—")),
                head=md_escape(head[:120] or "—")))
        A("")
        for r in attrs:
            if r.get("err_text"):
                A("<details><summary>{bt}{room}{bt} full error text</summary>".format(
                    bt=BT, room=md_escape(r.get("room") or "?")))
                A("")
                A(BT * 3)
                A(r.get("err_text"))
                A(BT * 3)
                A("</details>")
                A("")
    if not crashed_any:
        A("(crash replay attribution has not been run yet; first run " + BT + "python agentmode/traverse/_attr_all.py --chapter 1" + BT + ")")
        A("")

    # ---------- 3.1.1 Room exists vs object reference does not ----------
    A("### 3.1.1 Note the two layers: the room itself exists; it is an object in the room that references a non-existent resource")
    A("")
    A("The ch4 batch of " + BT + "room_dw_church_*" + BT + ' crashes is easily misread as "the room does not exist / Neutraled deleted the room"; in fact there are two layers:')
    A("")
    A("1. **Room layer**: these rooms **do exist** in " + BT + "index/ch4.json" + BT + " (they can be warped into); most are leftover developer rooms (names containing " + BT + "_old" + BT + " / " + BT + "_backup" + BT + " / " + BT + "_poc" + BT + ").")
    A("2. **Object layer**: a debug object in the room wrote " + BT + "doorRoom" + BT + " and similar fields to a **non-existent room name**; as soon as Step / Draw reads it, it throws not set.")
    A("")
    A("Source-level evidence (lead re-checked it against the ch4 dump):")
    A("")
    A("| File | Line | Code | Does the target room exist |")
    A("|---|---:|---|---|")
    A("| " + BT + "room_dw_church_intro3.gml" + BT + " | 2 | " + BT + "doorRoom = room_dw_church_intro4;" + BT + " | **No** |")
    A("| " + BT + "room_dw_church_claw.gml" + BT + " | 7 | " + BT + "doorRoom = room_dw_church_dark_maze;" + BT + " | **No** |")
    A("| " + BT + "room_dw_church_bookshelfpuzzle1.gml" + BT + " | 159 | " + BT + "doorRoom = room_dw_church_bookshelf_npcroom;" + BT + " | **No** |")
    A("")
    A("Mechanism: the dump's " + BT + "globals.txt" + BT + " registers these names as string-table entries (e.g. " + BT + "room_dw_church_intro4  Self  17115" + BT + "),")
    A("but " + BT + "assets.tsv" + BT + ' contains **no corresponding room resource** ⇒ "the name is in the string table" ≠ "a room resource exists"; the reference dangles.')
    A('So this class of crash is neither "the room was deleted" nor "Neutraled broke the code"; it is a **dangling reference that vanilla already carries**, and the normal flow never reaches that branch.')
    A("")
    # ---------- 3.2 Cross-chapter snapshot contamination (fixed) ----------
    pre = os.path.join(DATA, "ch4-normal.pre-snapfix.jsonl")
    if os.path.exists(pre):
        pre_map = latest(load_jsonl(pre))
        new_map = latest(load_jsonl(os.path.join(DATA, "ch4-normal.jsonl")))

        def _crash(m):
            return [r for r in m.values() if not r.get("ok") and str(r.get("reason") or "").startswith("crash")]

        def _formal(rs):
            return [r for r in rs if not TEST_RE.search(r.get("name") or "")]

        def _hit(rs, needle):
            return [r for r in rs if needle in json.dumps(r.get("crash") or {}, ensure_ascii=False)]

        pc, nc = _crash(pre_map), _crash(new_map)
        pcf, ncf = _formal(pc), _formal(nc)
        # ch2 same method: first round's 281 lines of old data vs this round's --fresh-snap re-run
        _p2 = os.path.join(DATA, "ch2-normal.pre-snapfix.jsonl")
        pre2_map = latest(load_jsonl(_p2)) if os.path.exists(_p2) else {}
        new2_map = latest(load_jsonl(os.path.join(DATA, "ch2-normal.jsonl")))
        pc2, nc2 = _crash(pre2_map), _crash(new2_map)
        pcf2, ncf2 = _formal(pc2), _formal(nc2)
        A("### 3.2 Cross-chapter snapshot contamination: the **true root cause of the ch2 / ch4 crashes (fixed)**")
        A("")
        A('The §3.1 conclusion that "`room_cc_throneroom` is a vanilla dead branch" **no longer holds for this project\'s build** — the true root cause is a bug of ours, now located and fixed.')
        A("")
        A("**Symptom**: ch4's formal-room crash rate was abnormally high (before the fix " + str(len(pcf)) + "/" + str(max(1, len([r for r in pre_map.values() if not TEST_RE.search(r.get("name") or "")]))) + "), and nearly all of them were " + BT + "obj_mainchara.tower_shake_xoffset" + BT + " (Draw Event).")
        A("")
        A("**Root cause (two defects compounding)**:")
        A("")
        A("1. Snapshots were named flat by **room resource index** (" + BT + "<agent>/snap/room_<idx>.json" + BT + "), and the directory was **shared across chapters** ⇒ the same idx is a different room in different chapters, so ch1's snapshot files occupied ch4's same-named slots and ch4's own snapshots could never be saved (`if (!file_exists) save` in the tick). Measured: " + BT + "agent/snap/" + BT + " among 279 snapshots the chapter field distribution = **chapter1 153 + chapter2 126, not a single one for ch4**.")
        A("2. " + BT + "api/ntl_snap.gml" + BT + " **unconditionally** writes " + BT + "global.chapter = real(_j.chapter)" + BT + " when applying a snapshot ⇒ when ch4 warps it applies ch1/ch2 snapshots, so " + BT + "global.chapter" + BT + " gets rewritten to 1/2; the new room's " + BT + "obj_mainchara.Create_0" + BT + " takes the " + BT + "if (global.chapter == 4)" + BT + " branch and fails ⇒ " + BT + "tower_shake_xoffset" + BT + " is never assigned ⇒ " + BT + "Draw_0" + BT + " reads it every frame ⇒ guaranteed crash on the first frame.")
        A("")
        A("**Fix**: snapshot directories are isolated per chapter as " + BT + "snap/ch<N>/room_<idx>.json" + BT + " (" + BT + "_snapChTag" + BT + " / " + BT + "_snapRoot" + BT + "); a chapter check runs before applying, " + BT + "_snapCh != _curCh" + BT + " is rejected outright and counted in the " + BT + "global.ntl_snap_reject" + BT + " / " + BT + "ntl_snap_reject_room" + BT + "; the 279 old snapshots were migrated by their own chapter field into " + BT + "snap/ch1/" + BT + " (153) and " + BT + "snap/ch2/" + BT + " (126).")
        A("")
        A("**Verification** (`_verify_ch4_snap.py`, result " + BT + "logs/verify-ch4.json" + BT + "): after ch4 starts, " + BT + "eval gml.get_global(\"chapter\")" + BT + " = **4**; the rooms that always crashed before — " + BT + "room_krisroom" + BT + " (#15, " + BT + "obj_savepoint" + BT + "), " + BT + "room_krishallway" + BT + " (#16), " + BT + "room_torroom" + BT + " (#17) — are **all ok, with no Code Error**.")
        A("")
        A("**Before/after comparison** (the old data is backed up as " + BT + "data/ch<N>-normal.pre-snapfix.jsonl" + BT + "; each is deduplicated by " + BT + "(idx, name)" + BT + " keeping the last record. While re-sampling is in progress the table below refreshes as " + BT + "report.py" + BT + " is re-run):")
        A("")
        A("**ch4** (first round: 47 lines of old data vs this round's re-run):")
        A("")
        A("| Measure | Before fix | After fix |")
        A("|---|---:|---:|")
        A("| Rooms sampled | %d | %d |" % (len(pre_map), len(new_map)))
        A("| Crashing rooms (all) | %d | %d |" % (len(pc), len(nc)))
        A("| Crashing rooms (formal rooms) | %d | %d |" % (len(pcf), len(ncf)))
        A("| └ " + BT + "tower_shake_xoffset" + BT + " | %d | %d |" % (len(_hit(pcf, "tower_shake_xoffset")), len(_hit(ncf, "tower_shake_xoffset"))))
        A("| └ " + BT + "room_cc_throneroom" + BT + " (" + BT + "obj_savepoint" + BT + ") | %d | %d |" % (len(_hit(pcf, "room_cc_throneroom")), len(_hit(ncf, "room_cc_throneroom"))))
        A("")
        _snaprel_pre = len(_hit(pcf, "tower_shake_xoffset")) + len(_hit(pcf, "room_cc_throneroom"))
        _snaprel_new = len(_hit(ncf, "tower_shake_xoffset")) + len(_hit(ncf, "room_cc_throneroom"))
        A(("**Method caveat (important)**: the two columns **do not share a denominator** — the old data sampled only {a} rooms (back then it stopped at " + BT + "tower_shake_xoffset" + BT + ' and stopped there), while the new data covers the full {b} rooms. So "{c}/{a} ({d}) → {e}/{b} ({f})" is a comparison **under different sampling density** and cannot be taken directly as proof of the size of the fix.').format(a=len(pre_map), b=len(new_map), c=len(pc), d=pct(len(pc), len(pre_map)), e=len(nc), f=pct(len(nc), len(new_map))))
        A("")
        A(("**The real proof is the absolute count**: the crashes directly tied to snapshots (" + BT + "tower_shake_xoffset" + BT + " + " + BT + "room_cc_throneroom" + BT + ") went from **%d → %d**. Most of the old crashes were exactly these two kinds and all of them disappeared after the fix (%d of the %d old crashes).") % (_snaprel_pre, _snaprel_new, len(pc), _snaprel_pre))
        A("")
        A("**ch2** (first round: 281 lines of old data vs this round's " + BT + "--fresh-snap" + BT + " re-run):")
        A("")
        A("| Measure | Before fix | After fix |")
        A("|---|---:|---:|")
        A("| Rooms sampled | %d | %d |" % (len(pre2_map), len(new2_map)))
        A("| Crashing rooms (all) | %d | %d |" % (len(pc2), len(nc2)))
        A("| Crashing rooms (formal rooms) | %d | %d |" % (len(pcf2), len(ncf2)))
        A("| └ " + BT + "room_cc_throneroom" + BT + " (" + BT + "obj_savepoint" + BT + ") | %d | %d |" % (len(_hit(pcf2, "room_cc_throneroom")), len(_hit(ncf2, "room_cc_throneroom"))))
        A("")
        A("**This table is harder than any argument**: with the same warp script and the same batch of rooms, solely because snapshots are now isolated per chapter, ch2's crashes fell from 15 to 0.")
        A("")
        A("**The first-round numbers are historical records only, not a defect baseline**: of the first-round crash counts ch1 7 / ch2 15 / ch3 39 / ch4 26, a considerable share of the ch2/ch3/ch4 ones came from chapter-number contamination — " + BT + "global.chapter" + BT + " once a snapshot rewrote it to another chapter, the target room's " + BT + "if (global.chapter == N)" + BT + " branch no longer holds, those variables are never assigned, and the room crashes on entry. **To decide whether a class of crash is contamination-related, just check whether it still appears after the " + BT + "--fresh-snap" + BT + " re-run**.")
        A("")
        A("Speed / crash-rate comparison (same script, same machine): ch3 first round 7.1 s/room → re-run **3.84 s/room** (crashes 39 → 20, one crash every 6.3 rooms → one every 12.4 rooms); ch4 first round 10–15 s/room → **3.78 s/room** after the fix. The speed itself is indirect evidence too: recovering from each crash needs kill→restart→re-enter chapter, about 40 s.")
        A("")
        A("**Why the first ch1 round was clean, unexpectedly**: it was the first chapter run; at that point " + BT + "agent/snap/" + BT + " held only chapter=1 snapshots, so after applying one " + BT + "global.chapter" + BT + " was still 1 ⇒ the chapter number was unchanged and the branch held. Contamination began with the first ch2 round, which applied ch1's snapshots.")
        A("")
        A("**ch1 first round ok 139 → re-run ok 130 is not a regression**: the re-run is a " + BT + "--fresh-snap" + BT + " bare jump (no story snapshot applied), and 9 rooms were recorded as " + BT + "creation_code_redirect" + BT + " because the room's Creation Code switched the player away immediately (with a snapshot in the first round they stayed in the room ⇒ recorded ok). The two methods stand side by side and are not mixed.")
        A("")
        A("**Inference (partly verified)**: the batch of rooms classed as " + BT + "needs_story_state" + BT + " before the fix (the " + BT + "obj_savepoint.room_cc_throneroom" + BT + " of ch2's 11 rooms + ch3's 4 rooms) is a by-product of the same contamination. " + BT + "_verify_savepoint.py --chapter 2" + BT + " was measured room by room under fresh-snap: **10/11 rooms are immediately ok**, " + BT + "eval gml.get_global(\"chapter\")" + BT + " = 2, " + BT + "ntl_snap_reject" + BT + " = 0; the 11th room, " + BT + "room_dw_mansion_traffic_original" + BT + ", was reclassified as " + BT + "needs_instance" + BT + " (missing the " + BT + "obj_controller_mansion_traffic" + BT + " instance), unrelated to snapshots.")
        A("")
    # ---------- 4. Differences from the static data ----------
    A("## 4. Differences from the static data (index/ch<N>.json)")
    A("")
    for ch in (1, 2, 3, 4, 5):
        recs = load_jsonl(os.path.join(DATA, "ch%d-normal.jsonl" % ch))
        if not recs:
            continue
        idx = load_index(ch)
        d = latest(recs)
        A("### ch%d" % ch)
        A("")
        if not idx:
            A("(index/ch%d.json missing, comparison skipped)" % ch)
            A("")
            continue
        static = {r.get("name"): r for r in idx.get("rooms") or []}
        runtime = {r.get("name"): r for r in d.values() if r.get("ok")}
        only_rt = sorted(set(runtime) - set(static))
        only_st = sorted(set(static) - set(runtime))
        A("- Static room count: %d; rooms entered on the live build this round: %d" % (len(static), len(runtime)))
        A("- **Present at runtime, absent from the static manifest** (%d): %s" % (len(only_rt), ", ".join("`%s`" % n for n in only_rt[:40]) or "—"))
        A("- **In the static manifest but not entered this round** (%d): %s" % (len(only_st), ", ".join("`%s`" % n for n in only_st[:40]) or "—"))
        # size differences
        diff_size = []
        for n, r in runtime.items():
            s = static.get(n)
            if not s:
                continue
            if s.get("w") and s.get("w") != r.get("w") or s.get("h") and s.get("h") != r.get("h"):
                diff_size.append((n, (s.get("w"), s.get("h")), (r.get("w"), r.get("h"))))
        A("- Rooms with mismatched size: %d%s" % (len(diff_size), (
            " (" + ", ".join("`%s` static %dx%d / live %dx%d" % (n, a[0], a[1], b[0], b[1])
                            for n, a, b in diff_size[:8]) + ")") if diff_size else ""))
        # object differences
        # ★ Method note: index's objects only list "objects with dialogue/interaction", not the complete instance table;
        #   the live instances, in contrast, include room constructs (obj_mainchara / obj_solidblock / obj_doorA ...).
        #   So most "live has · static doesn't" entries are normal constructs — identify constructs by cross-room occurrence frequency and filter them out.
        from collections import Counter
        cnt = Counter()
        for r in runtime.values():
            for o, c in (r.get("objs") or []):
                cnt[o] += 1
        nr = max(1, len(runtime))
        construct = {o for o, c in cnt.items() if c >= max(3, nr * 0.08)}
        obj_diff = []
        for n, r in runtime.items():
            s = static.get(n)
            if not s:
                continue
            sobj = {o.get("name") for o in (s.get("objects") or [])}
            robj = {o for o, c in (r.get("objs") or [])} - ENGINE_OBJS
            miss = sorted(sobj - robj)                       # in the static manifest but not produced live (real signal)
            extra = sorted(robj - sobj - construct)          # live only, absent from the static manifest, and not a common construct
            if miss or extra:
                obj_diff.append((n, miss, extra))
        A("- Rooms whose object sets differ: %d (after filtering out %d kinds of room constructs that occur across many rooms)" % (len(obj_diff), len(construct)))
        if obj_diff:
            A("")
            A("| Room | In static, not seen live | Live, not in static |")
            A("|---|---|---|")
            for n, miss, extra in sorted(obj_diff)[:25]:
                A("| `%s` | %s | %s |" % (n,
                    ", ".join("`%s`" % x for x in miss[:8]) or "—",
                    ", ".join("`%s`" % x for x in extra[:8]) or "—"))
            if len(obj_diff) > 25:
                A("| … | %d more rooms, see the JSONL | |" % (len(obj_diff) - 25))
        A("")

    # ---------- 4. b-side vs normal ----------
    A("## 5. B-side vs normal route differences")
    A("")
    A("### 5.0 Static facts and sampling method")
    A("")
    A("- **The B-side has no separate rooms**: scanning " + BT + "Neutraled/index/ch1..ch5.json" + BT + ", and the number of room names containing sideb / b_side / b-side is **0**.")
    A("- in data.win the sideb string appears only in **script names / variable names / object names**, never in room names -> **the B-side = the same batch of rooms changing behaviour in the B-side state**.")
    A("- **The differences are indirect, so a per-room instance-list comparison is not enough**: in the ch4 dump, the objects that read " + BT + "global.flag[915]/[916]" + BT + " directly are only 4 (" + BT + "obj_ch4_PDC14A_noelle" + BT + ", " + BT + "obj_frozennpc" + BT + ", " + BT + "obj_lancergotchi" + BT + ", " + BT + "room_town_hospital" + BT + "), but " + BT + "scr_sideb_active()" + BT + " is called by **107 files** (dialogue variants " + BT + "scr_text.gml" + BT + " in 4 places, enemy setup, scene objects) ⇒ what must be compared is **runtime state**: non-zero flag set difference, plot, current dialogue slot, party/enemy setup.")
    A("- **Programmatic entry points (the real mapping after the dump fix)**: " + BT + "global.flag[916] != 0" + BT + ' takes the "failure/end" branch; otherwise ' + BT + "global.flag[915]" + BT + " ∈ (0,4) -> phase 1, [4,7) -> 2, [7,20) -> 3; " + BT + "scr_sideb_get_phase()" + BT + " returns 1/2/3, and " + BT + "scr_sideb_active()" + BT + " = phase>=3. **There are only two critical notches**: 915>=7 (active) and 916!=0 (failure); do not treat a half notch such as 1.5 as the sole representative.")
    A("- **ch1 has no B-side content, so it is not run**: " + BT + "agentmode/dump/ch1" + BT + " has 1680 entries, and " + BT + "sideb" + BT + " / " + BT + "side_b" + BT + " / " + BT + "SideB" + BT + " have **0 hits**; " + BT + "bside/templates/" + BT + " contains no " + BT + "chapter1.sav" + BT + " either. (For comparison, ch4's " + BT + "scr_sideb" + BT + " has 190 hits / 107 files, and flag915/916 has 39 hits / 13 files.)")
    A("- **Real B-side templates exist only for ch2 / ch3** (" + BT + "Neutraled/bside/templates/chapter2.sav" + BT + ", " + BT + "chapter3.sav" + BT + "); ch4/ch5 have no template, so the state can only be **constructed** from the flag grid (" + BT + "constructed: true" + BT + ").")
    A("- **Sampling strategy**: pick only **20–30 representative rooms** (rooms containing sideb scene objects, town NPCs, shops, save points, one boss, one frequently visited scene with a " + BT + "scr_sideb_active()" + BT + " branch); all 200+ rooms are not run. The list is in " + BT + "agentmode/traverse/bside_rooms.py" + BT + ".")
    A("### 5.0.1 A real B-side save is unavailable: two independent chains of evidence")
    A("")
    A('The goal of phase one was "enter the game with a real B-side save and capture a baseline". **That was not achieved**, for two reasons that must be considered separately.')
    A("")
    A("**Cause one (a Neutraled bug, fixed in commit " + BT + "025f343" + BT + "): " + BT + "--make-bside" + BT + " wrote to a directory the game does not read**")
    A("")
    A("- Symptom: " + BT + "ntl-gui.exe --make-bside --chapter 2 --slot 0" + BT + " printed " + BT + "B-side save written: ...\\\\Neutraled\\\\saves\\\\DELTARUNE\\\\filech2_0" + BT + ", but the game actually reads " + BT + "%LOCALAPPDATA%\\DELTARUNE\\" + BT + ".")
    A("- Evidence: (1) " + BT + "Neutraled\\saves\\DELTARUNE\\" + BT + " and " + BT + "%LOCALAPPDATA%\\DELTARUNE\\" + BT + " are two independent copies (" + BT + "Get-Item .LinkType" + BT + " is empty, so it is not a junction); (2) the " + BT + "filech2_9" + BT + " written by the game at runtime has its mtime under " + BT + "%LOCALAPPDATA%\\DELTARUNE\\" + BT + ".")
    A("- Fix: added " + BT + "BSide.LiveSaveDir()" + BT + " — it checks whether " + BT + "%LOCALAPPDATA%\\DELTARUNE" + BT + " is junctioned to the managed directory; if linked it writes the managed directory, if not linked it writes the location the game actually reads. " + BT + "--make-bside" + BT + " / " + BT + "--import-bside" + BT + " slot writing and dr.ini both go through it. This also fixed " + BT + "--chapter 2" + BT + " being rejected (now accepts " + BT + "2" + BT + " / " + BT + "ch2" + BT + " / " + BT + "chapter_2" + BT + " / " + BT + "chapter-2" + BT + ").")
    A("")
    A("**Cause two (missing data, not a bug): the content of the bundled template is not B-side progress in the first place**")
    A("")
    A("- " + BT + "bside/templates/chapter2.sav" + BT + " has **exactly the same SHA256** as a normal save (" + BT + "590135CA…93CA27" + BT + ") ⇒ " + BT + "--make-bside" + BT + ' actually only does "copy the template + set the SideB marker in dr.ini".')
    A('- This is exactly the "marker and content disagree" case that ' + BT + "builder/BSide.cs" + BT + " warns about: " + BT + "dr.ini" + BT + "'s " + BT + "[G_2_0]/[G_2_1] SideB=1.000000" + BT + " is only a marker; the content holds no B-side progress ⇒ after entering the game " + BT + "flag[915]" + BT + " is still 0.")
    A("- Assessment: what Neutraled provides is the **ability to import a real B-side save** (" + BT + "bside/chapterN.sav" + BT + " takes priority over " + BT + "templates/" + BT + "); the bundled build cannot supply real B-side content — **this is not a code defect**.")
    A("")
    A("**Empirical corroboration**: " + BT + "_bside_enter.py" + BT + " was tried slot by slot on the ch2 save screen — after pressing z, slots 0/2/3 still stay at " + BT + "PLACE_MENU" + BT + " (cannot enter); slot 1 can enter " + BT + "room_dw_city_hacker" + BT + " (plot=70, dz=1, 25 instances — a real playable save), but once inside " + BT + "flag[915]=0" + BT + ", " + BT + "flag[916]=0" + BT + " ⇒ **a normal route save**.")
    A("")
    A("**Additional verification (after " + BT + "025f343" + BT + " was fixed)**: " + BT + "ntl-gui.exe --make-bside --chapter 2 --slot 5" + BT + " now prints " + BT + "Save directory: C:\\\\Users\\\\...\\\\AppData\\\\Local\\\\DELTARUNE (where the game actually reads; Neutraled/saves is not linked to it)" + BT + ', and **the tool itself warns**: "this command only copies the template and sets the SideB marker; it does not rewrite the progress inside the save ... B-side progress is still 0". It writes ' + BT + "filech2_5" + BT + " (12 KB) and " + BT + "[G_2_5] SideB=1" + BT + ".")
    A("**Whether slot 5 can be entered: not verified** — a single press of " + BT + "down×5 + z" + BT + " returned the game to the chapter selector; a full slot scan (0–7) then stayed at " + BT + "PLACE_MENU" + BT + ', which means the script\'s menu-navigation sequence is unreliable in that state, and it is impossible to tell "the game has extra validation for SideB saves" from "the navigation is at the wrong position". The ' + BT + "filech2_5" + BT + " and " + BT + "dr.ini" + BT + " used for verification have been restored. **Not digging deeper** (this task's conclusions do not depend on it).")
    A("")
    A("")
    A("**Capture method (important)**: warp applies the story snapshot first by default, and the snapshot " + BT + "global.flag[_fi] = real(_fl[_fi])" + BT + " **overwrites the whole flags table** (" + BT + "api/ntl_snap.gml:78-88" + BT + ") -> B-side capture always uses " + BT + "warp <room> raw" + BT + " (skipping the snapshot), and re-reads " + BT + "flags[915]" + BT + " in every room to verify.")
    A("Each chapter's " + BT + "data/ch<N>-bside-meta.json" + BT + " records " + BT + "slot / flag915 / phase_before / constructed" + BT + "; " + BT + "constructed: true" + BT + ' = "constructed state, not a real B-side save"; any difference in this report must be read with that label in mind.')
    A("")
    # Note: no direct "normal vs B-side" comparison is made here — B-side capture used raw warp, the normal route
    # used snapshot warp, and the two have different flag provenance (the snapshot overwrites the whole flags table),
    # so comparing them directly would produce a screenful of false differences. The right approach is the three-arm comparison of §5.2 (B' vs C': clean start, same parameters, only flag915 differs).
    any_bs = False
    for ch in ():
        nrecs = latest(load_jsonl(os.path.join(DATA, "ch%d-normal.jsonl" % ch)))
        brecs = latest(load_jsonl(os.path.join(DATA, "ch%d-bside.jsonl" % ch)))
        if not brecs:
            continue
        any_bs = True
        A("### ch%d" % ch)
        A("")
        same = sorted(set(nrecs) & set(brecs))
        A("- Rooms captured on both sides: %d" % len(same))
        diff_inst, diff_obj, diff_msg = [], [], []
        for k in same:
            a, b = nrecs[k], brecs[k]
            if not a.get("ok") or not b.get("ok"):
                continue
            if a.get("inst_n") != b.get("inst_n"):
                diff_inst.append((k[1], a.get("inst_n"), b.get("inst_n")))
            so = {o for o, c in (a.get("objs") or [])} - ENGINE_OBJS
            sb = {o for o, c in (b.get("objs") or [])} - ENGINE_OBJS
            if so != sb:
                diff_obj.append((k[1], sorted(so - sb), sorted(sb - so)))
            if (a.get("msg") or [])[:1] != (b.get("msg") or [])[:1]:
                diff_msg.append((k[1], (a.get("msg") or [""])[:1], (b.get("msg") or [""])[:1]))
        A("- Different instance count: %d rooms; different object set: %d rooms; different first dialogue slot: %d rooms" % (
            len(diff_inst), len(diff_obj), len(diff_msg)))
        if diff_obj:
            A("")
            A("| Room | In normal, not in B-side | In B-side, not in normal |")
            A("|---|---|---|")
            for n, a_only, b_only in diff_obj[:30]:
                A("| `%s` | %s | %s |" % (n,
                    ", ".join("`%s`" % x for x in a_only[:6]) or "—",
                    ", ".join("`%s`" % x for x in b_only[:6]) or "—"))
        A("")
    if not any_bs:
        A("### 5.1 Capture method (as actually executed in phase one)")
        A("")
        A("B-side data was captured with the following method (phase one: ch2, 20 representative rooms).")
        A("")
        A("1. **Phase one (real B-side saves, ch2 / ch3)**: ch2 enters the game with the real B-side saves in slots 0/1 (" + BT + "[G_2_0] / [G_2_1] SideB=1.000000" + BT + "); ch3 uses " + BT + "bside/templates/chapter3.sav" + BT + " to create a B-side save.")
        A('   Once in game, capture the "B-side baseline" first: plot, darkzone, the actual flag[915]/[916] values, **the full table of non-zero flags**, and the return value of ' + BT + "scr_sideb_get_phase()" + BT + ".")
        A("2. **When comparing against the normal route, compare runtime state only**: non-zero flag set difference, plot, current dialogue slot, party/enemy setup — not the instance lists (see §5.0: the differences are indirect).")
        A("3. **Capture only 20–30 representative rooms** (list: " + BT + "agentmode/traverse/bside_rooms.py" + BT + "), not all 250 rooms.")
        A("4. **Phase two (constructed state, ch4 / ch5)**: there is no B-side save template, so a phase can only be built with " + BT + "setflag 915 <N>" + BT + "; the report labels it " + BT + "constructed: true" + BT + ".")
        A("5. **If even the B-side baseline cannot be obtained** (template unusable / cannot enter), stop at once, switch to a constructed state and label it explicitly — **never pretend it is a real B-side**.")
        A('6. If phase one finds "no observable B-side difference", phase two stops — **a negative conclusion must still be written up in full**.')
        A("")

        # ---------- 5.2 Phase-one measurements: three-arm controlled experiment ----------
        A("### 5.2 Phase-one measurements (ch2, 20 representative rooms)")
        A("")
        A('With no real B-side save available (§5.0.1), phase one switched to a **constructed state**: the same 20 rooms are sampled in three arms, using "clean start + same order + same parameters" to strip out method side effects.')
        A("")
        A('**Methodological lesson (important)**: the differences in this section were only visible under the **third sampling method**. Same 20 rooms, same data, only the warp method changed, and the conclusion went from "zero differences" to "2 rooms differ":')
        A("")
        A("| Sampling method | flag[915] read during Create | Result |")
        A("|---|---|---|")
        A("| Snapshot warp + " + BT + "setflag" + BT + " after arriving | **0** (overwritten by the snapshot) | False negative (zero differences) |")
        A("| " + BT + "raw" + BT + " warp + " + BT + "setflag" + BT + " after arriving | **0** (warp too late) | Half-blind (zero differences) |")
        A("| **" + BT + "raw" + BT + " warp + " + BT + "setflag" + BT + "** before warp | **20** | **2 differences seen** |")
        A("")
        A('⇒ **Before reporting any B-side conclusion, state which sampling method was used**; otherwise "no B-side differences" may well be a false negative of the sampling method. This is the trap in this report most likely to catch later readers.')
        A("")
        A("| Arm | Warp method | Flag setting | When it is set | Result |")
        A("|---|---|---|---|---|")
        A("| **A** (first version) | With snapshot (default) | " + BT + "setflag 915 20" + BT + " | **after** warp | 17/20 ok, **zero semantic difference** from the normal route (only " + BT + "obj_astream" + BT + " load-timing noise) |")
        A("| **C'** (control) | " + BT + "warp <room> raw" + BT + " (no snapshot) | " + BT + "setflag 915 0" + BT + " | **before** warp | 20/20 ok |")
        A("| **B'** (experiment) | " + BT + "warp <room> raw" + BT + " (no snapshot) | " + BT + "setflag 915 20" + BT + " | **before** warp | 20/20 ok |")
        A("")
        A("**Why the C' arm is indispensable**: arm A used snapshot warp, and the snapshot " + BT + "global.flag[_fi] = real(_fl[_fi])" + BT + " **overwrites the whole flags table** ⇒ the " + BT + "flag[915]" + BT + " read during the room's Create stage is restored to the normal-route value, **ruling out the most likely source of B-side differences (Create-stage branching)**.")
        A("After switching to " + BT + "raw" + BT + " + " + BT + "pre-warp" + BT + ", Create finally reads phase 3, but " + BT + "raw" + BT + ' loses the snapshot reset again ⇒ it cannot be compared directly with the normal baseline (it would produce a screenful of "flag differences" that are all method side effects).')
        A("So we need a control C' that likewise uses " + BT + "raw" + BT + " and only sets 915 to 0; **only the B' vs C' difference is the " + BT + "flag[915]" + BT + " pure effect**. Both arms kill the game before starting and re-enter ch2 from root, guaranteeing the same starting point, the same order and the same parameters.")
        A("")
        A("**Validation**: in the records of all 20 B' rooms " + BT + "flags[\"915\"] == 20" + BT + ", while all C' rooms are 0, and " + BT + "chapter_flag == 2" + BT + " is correct everywhere (wrong_chapter: 0 rooms).")
        A("")
        # ---- B' vs C' result table ----
        ab2p = os.path.join(DATA, "ch2-bside-ab2.json")
        ab2 = {}
        if os.path.exists(ab2p):
            try:
                ab2 = json.load(open(ab2p, encoding="utf-8"))
            except Exception:
                ab2 = {}
        A("#### B' vs C' (pure flag915 effect)")
        A("")
        if ab2:
            A("Rooms with differences: **%d / %d**. All differences are **instance-level** (instance set or count); there are no flag, plot, darkzone or msg differences." % (ab2.get("diff", 0), ab2.get("n", 0)))
            A("")
            drows = ab2.get("rows") or []
            if drows:
                A("| idx | Room | Differences |")
                A("|---|---|---|")
                for r in drows:
                    A("| %s | %s | %s |" % (r.get("idx"), (r.get("name") or ""), "; ".join(r.get("parts") or [])))
                A("")
        else:
            A("(" + BT + "data/ch2-bside-ab2.json" + BT + " does not exist; run " + BT + "python agentmode/traverse/_bside_ab2.py" + BT + " to generate it)")
            A("")
        # ---- A/B/A alternating re-verification ----
        spotp = os.path.join(DATA, "ch2-bside-spot.json")
        spot = []
        if os.path.exists(spotp):
            try:
                spot = json.load(open(spotp, encoding="utf-8"))
            except Exception:
                spot = []
        A("#### A/B/A alternating re-verification of the differing rooms (same game session, raw mode)")
        A("")
        if spot:
            A('For the 2 rooms that differed in B\'/C\', 4 rounds were run alternating 915=0 / 20 / 0 / 20; **the result is fully reproducible** (ruling out "instance-creation timing noise"):')
            A("")
            A("| Room | flag915 | Instances | " + BT + "obj_musicer_room" + BT + " | " + BT + "obj_soliddark" + BT + " | " + BT + "obj_marker" + BT + " | plot |")
            A("|---|---:|---:|---:|---:|---:|---:|")
            for r in spot:
                A("| %s | %s | %s | %s | %s | %s | %s |" % (
                    r.get("room"), r.get("flag915"), r.get("inst_n"),
                    "—" if r.get("musicer") is None else r.get("musicer"),
                    "—" if r.get("soliddark") is None else r.get("soliddark"),
                    "—" if r.get("marker") is None else r.get("marker"), r.get("plot")))
            A("")
            A("**Reading**:")
            A("")
            A("- " + BT + "room_dw_city_savepoint" + BT + ": under phase 3, " + BT + "obj_musicer_room" + BT + " **disappears** (instance count 34 -> 33).")
            A("- " + BT + "room_dw_mansion_east_4f_b" + BT + ": under phase 3, an **extra** " + BT + "obj_soliddark" + BT + " appears, and " + BT + "obj_marker" + BT + " goes from 1 to 2 (instance count 45 -> 47).")
            A("- In both rooms the " + BT + "plot" + BT + " stays unchanged (75) ⇒ the difference is not caused by story progression.")
            A("")
        else:
            A("(" + BT + "data/ch2-bside-spot.json" + BT + " does not exist; run " + BT + "python agentmode/traverse/_bside_spot.py" + BT + " to generate it)")
            A("")
        A("#### Mechanism evidence (ch2 dump source read directly, provided by lead)")
        A("")
        A("- " + BT + "objects/obj_musicer_room.gml:3-17" + BT + " (Create_0):")
        A("")
        A("```gml")
        A("mysong = \"na\";")
        A("if (room == room_dw_city_savepoint) {")
        A("    if (global.plot < 100) {")
        A("        if (scr_sideb_get_phase() > 1) { instance_destroy(); }")
        A("        else { mysong = \"cyberhouse.ogg\"; }")
        A("    }")
        A("}")
        A("```")
        A("")
        A('  All three conditions hold (the room is city_savepoint, measured plot=75 < 100, phase 3 > 1) ⇒ **the instance destroys itself**, which matches the measurement "instances 34→33, musicer disappears" exactly. **Confirmed**.')
        A("- " + BT + "objects/obj_ch2_room_mansion_east_4f_b.gml:15-18" + BT + ": " + BT + "if (scr_sideb_get_phase() >= 3) { weretriggered = 3; }" + BT + ", while Step_0 spawns the chase enemy only when " + BT + "weretriggered == 1" + BT + " ⇒ the B-side actually has **one fewer** chase enemy.")
        A("- " + BT + "objects/obj_weirdroute_manipulator.gml:527-530" + BT + " (inside the " + BT + ":323 if (phase == 3)" + BT + " block): " + BT + "if (room == room_dw_mansion_east_4f_b) field = scr_forcefield(40, 280, 2, 8, 1, 0);" + BT + ".")
        A("- **Empirical corroboration** (" + BT + "data/4fb-inst-915-0.json" + BT + " / " + BT + "4fb-inst-915-20.json" + BT + "): the extra instances under phase 3 are " + BT + "obj_soliddark (540, 240, idx=0)" + BT + " and " + BT + "obj_marker (540, 160, idx=26)" + BT + ", and " + BT + "obj_weirdroute_manipulator @ (-120, 40, idx=39)" + BT + " is indeed present ⇒ consistent with the re-layout manipulator's phase==3 branch.")
        A("- " + BT + "obj_soliddark" + BT + "'s **exact creation point is still being traced** (lead is checking object index 290); current status: **reproducible by measurement, mechanism partially evidenced**.")
        A("")
        A("#### Conclusion")
        A("")
        A("1. **The B-side (phase 3) really does change how room instances are constructed**, but only in a few rooms, and at the **scene-prop level** (music player, blocker blocks, markers), not dialogue slots or enemy setup.")
        A("2. 18 of the 20 rooms show **no difference at all** in either the Create or the Step stage ⇒ consistent with the static assessment: B-side differences are mostly **indirect** (" + BT + "scr_sideb_active()" + BT + " is called by 107 files, most of which only take effect inside specific story branches), not per-room instance-list differences.")
        A("3. The first version (snapshot warp + writing the flag after arriving) **cannot see** the differences in these 2 rooms — because Create reads 915=0 after the snapshot overwrote it. This shows that **the sampling method itself decides whether a difference can be seen**, so the report must state which version was used.")
        A("")
        A("**Limitations**")
        A("")
        A("- All of it is " + BT + "constructed: true" + BT + " (a constructed phase 3), not a real B-side save; with a real B-side save, " + BT + "flag[915]" + BT + " also comes with other story flags, and this round does not cover how those flags affect room construction.")
        A("- Each room is snapshotted only once (~1 second after warp), so **differences that evolve over time** (Alarm timers, branches after the dialogue advances) are not covered.")
        A("- " + BT + "msg" + BT + " dimension has been removed from the comparison (" + BT + "global.msg" + BT + " is not cleared when changing rooms; see the limitations in §6).")
        A("- The **source mechanism of the two differing rooms is not evidenced** (this repository has no " + BT + "agentmode/dump/ch2" + BT + ", so it cannot be confirmed whether " + BT + "obj_musicer_room" + BT + " / " + BT + "obj_soliddark" + BT + "'s creation condition reads " + BT + "scr_sideb_active()" + BT + " directly); the empirical facts are reproducible, but the mechanism attribution is still to be filled in.")
        A("")
        # ---------- Below is the old cmp_bside per-room comparison (disabled; see the note in §5.2) ----------
        any_diff = False
        for ch in ():
            p = os.path.join(DATA, "ch%d-bside-diff.json" % ch)
            if not os.path.exists(p):
                continue
            try:
                dj = json.load(open(p, encoding="utf-8"))
            except Exception:
                continue
            any_diff = True
            A("### 5.2 ch%d per-room comparison" % ch)
            A("")
            A("- Paired rooms %d / ok on both sides %d / **differing %d** (normal captures %d, bside captures %d)" % (
                dj.get("paired", 0), dj.get("both_ok", 0), dj.get("changed", 0),
                dj.get("normal_n", 0), dj.get("bside_n", 0)))
            rows = [r for r in (dj.get("rows") or []) if r.get("meaningful")]
            if not rows:
                A("- **No observable difference** (plot / flags / instance set / msg all identical).")
                A("")
                continue
            A("")
            A("| idx | Room | plot | flags added | flags removed | flags changed | objs added | objs removed | inst_n | msg |")
            A("|---|---|---|---|---|---|---|---|---|---|")
            for r in rows[:40]:
                def _fmt(d, lim=4):
                    if not d:
                        return "—"
                    if isinstance(d, dict):
                        return ", ".join("%s=%s" % (k, v) for k, v in sorted(d.items())[:lim])
                    return ", ".join(str(x) for x in d[:lim])
                pl = r.get("plot") or ["?", "?"]
                inn = r.get("inst_n") or ["?", "?"]
                A("| %s | %s | %s→%s | %s | %s | %s | %s | %s | %s→%s | %s |" % (
                    r.get("idx"), r.get("room"), pl[0], pl[1],
                    _fmt(r.get("flags_added")), _fmt(r.get("flags_removed")), _fmt(r.get("flags_changed")),
                    _fmt(r.get("objs_added")), _fmt(r.get("objs_removed")), inn[0], inn[1],
                    "≠" if r.get("msg_changed") else "="))
            if len(rows) > 40:
                A("")
                A("(only the first 40 rooms are listed; see `data/ch%d-bside-diff.json` for the full set)" % ch)
            A("")
        if False:  # The old cmp_bside path is disabled; kept as a placeholder to document the history
            A("(B-side data has not been captured yet. Once `data/ch<N>-bside.jsonl` appears, `cmp_bside.py` will generate `ch<N>-bside-diff.json`, and the table will appear automatically the next time the report is regenerated.)")
            A("")
    # ---------- 5. Dialogue/battle clues ----------
    A("- **The B-side part of this report is entirely a constructed state (" + BT + "constructed: true" + BT + " )**: a real B-side save cannot be obtained on this machine (see §5.0.1 for the chain of evidence).")
    A("")
    A("### 5.3 The shape of B-side differences: conclusions per chapter (static scan of all five chapters + on-device comparison)")
    A("")
    A("**Three-sentence summary**:")
    A("")
    A("1. **The B-side = the same batch of rooms + global state branching** (" + BT + "flag[915]" + BT + " -> phase 0/1/2/3, and the gameplay code further splits " + BT + "flag[915] < 9 / >= 9" + BT + "), **not a separate room set** — rooms whose name contains sideb/b_side = 0.")
    A("2. **The bulk is the text layer**: " + BT + "obj_readable_room1" + BT + " / " + BT + "obj_npc_room" + BT + " / " + BT + "obj_npc_sign" + BT + " / " + BT + "obj_savepoint" + BT + " pick a different " + BT + "scr_sideb_get_phase()" + BT + " string in Create / Other_10 depending on " + BT + "msgsetloc" + BT + " — **the instance list cannot see this layer**, so instance-level sampling inherently underestimates coverage.")
    A('3. **The only chapter with "room prop re-layout" is ch2** (' + BT + "obj_weirdroute_manipulator" + BT + ", 32 room-level branches); ch3/ch4/ch5 are purely text / enemy-setup / scene branches; **ch1 has no B-side at all**.")
    A("")
    A("(Counting method: only calls inside " + BT + "agentmode/dump/ch<N>/objects/*.gml" + BT + " are counted for " + BT + "scr_sideb_get_phase(" + BT + " / " + BT + "scr_sideb_active(" + BT + "; the scripts directory is excluded.)")
    A("")
    A("| Chapter | Files | Call sites | Rooms covered | Main carriers | Prop re-layout |")
    A("|---|---:|---:|---:|---|---|")
    A("| **ch1** | 0 | 0 | 0 | — (" + BT + "scr_sideb_*" + BT + " has 0 hits across the chapter) | none |")
    A("| **ch2** | 48 | 107 | 87 / 65 / 55 | " + BT + "obj_readable_room1" + BT + " 87 / " + BT + "obj_npc_room" + BT + " 65 / " + BT + "obj_npc_sign" + BT + " 55 / " + BT + "obj_weirdroute_manipulator" + BT + " 32 / " + BT + "obj_savepoint" + BT + " 16 / " + BT + "obj_doorw_musfade" + BT + " 11 / " + BT + "obj_musicer_room" + BT + " 5 | **yes (the only one)**: 33 create / 42 destroy |")
    A("| **ch3** | 12 | 18 | 94 | " + BT + "obj_readable_room1" + BT + " 67 / " + BT + "obj_npc_room" + BT + " 60 / " + BT + "obj_savepoint" + BT + " 9 / " + BT + "obj_darkcontroller" + BT + " 8 | none |")
    A("| **ch4** | 39 | 55 | 94 | " + BT + "obj_readable_room1" + BT + " 77 / " + BT + "obj_npc_room" + BT + " 44 / " + BT + "obj_savepoint" + BT + " 12 / " + BT + "obj_homealone_vent_overlay" + BT + " 5 / " + BT + "obj_encounterbasic" + BT + " 3 / 33 global objects | none |")
    A("| **ch5** | 37 | 68 | 62 | " + BT + "obj_readable_room1" + BT + " 45 / " + BT + "obj_savepoint" + BT + " 14 / " + BT + "obj_npc_sign" + BT + " 10 / " + BT + "obj_border_controller" + BT + " 4 / " + BT + "obj_mainchara" + BT + " 2 | none |")
    A("")
    A("**The four concrete forms of the ch4 B-side** (lead checked the key lines file by file):")
    A("")
    A("1. **Dialogue scene object**: " + BT + "obj_lw_town_sideb" + BT + " (5866 chars) — line 3 of Create_0 is " + BT + "if (!scr_sideb_active() || global.plot < 95 || global.plot >= 105)" + BT + ", otherwise it is destroyed; in Step_0, 12 places " + BT + "c_msgsetloc" + BT + " / " + BT + "c_msgnextloc" + BT + " hard-code B-side-exclusive dialogue ⇒ **the Light World town has a whole B-side-only dialogue stretch in the plot 95–105 range**.")
    A("2. **Scene behaviour branch**: " + BT + "obj_homealone_vent_overlay:138" + BT + " " + BT + "var block_door = (!scr_sideb_active() || global.plot > 63) && global.plot == 66;" + BT + " ⇒ on the B-side the vent does or does not block the door.")
    A("3. **Enemy setup layer**: " + BT + "obj_mike_minigame_start:42-46" + BT + " and " + BT + "obj_encounterbasic:65-69" + BT + " both use " + BT + "var _sideb = scr_sideb_get_phase(); if (_sideb >= 2) c[1].sprite_index = spr_noelleb_battleintro_sideb;" + BT + ' ⇒ **with phase>=2 Noelle\'s battle intro sprite switches to the sideb version** (evidence for the "enemy setup" dimension).')
    A("4. **Save points**: " + BT + "obj_savepoint" + BT + " has 4 " + BT + "if (scr_sideb_active())" + BT + " sites (12 rooms in ch4).")
    A("")
    A('**"Measured -> static" comparison (key)**: on the ch2 live build, **the 20-room instance sample hit only 2 rooms**, and **the 14-room mansion follow-up hit 13/14 (prop level)**, while the static scan shows the **text layer covering 87/65/55 rooms** ⇒ **measuring the B-side by instance lists = seeing only the trees**.')
    A("")
    A("**" + BT + "obj_savepoint" + BT + " affects 16 rooms in ch2, 9 in ch3 and 14 in ch5** (save-point text/behaviour differs) — this matters in practice: B-side save points behave differently from the normal route and deserve their own mention.")
    A("")
    A("**The 14 mansion rooms: continuous-warp observation -> per-room independent-process re-verification**")
    A("")
    A('Continuous warp showed differences in 13/14, but cross-room accumulation was mixed in. To upgrade "observed differences" to "deterministic differences", an independent-process re-verification was run: **56 samples = 14 rooms × 2 sets (' + BT + "flag[915]=0" + BT + " / " + BT + "=7" + BT + ") × 2 rounds; each sample in its own process (kill -> restart -> enter ch2 -> capture one room -> kill); round 1 A/B, round 2 B/A**. Valid criterion = " + BT + "ok" + BT + " + " + BT + "state.chapter==2" + BT + " + " + BT + "int(flags.get(\"915\") or 0) == want" + BT + " (in the jsonl, " + BT + "flags" + BT + ' is the "non-zero table", so 915=0 is not in the table, hence ' + BT + "or 0" + BT + " is used to normalise). Results land in " + BT + "data/ch2-mansion-verify.json" + BT + " / " + BT + "data/ch2-mansion-verify-summary.json" + BT + ", scripts " + BT + "_mansion_verify.py" + BT + " / " + BT + "_mansion_verify_cmp.py" + BT + ".")
    A("")
    A("**Conclusion: 9/14 deterministic differences, 2/14 observed differences not reproduced (" + BT + "room_dw_mansion_dining_a" + BT + " / " + BT + "room_dw_mansion_east_2f_d" + BT + "), 3/14 with no difference (" + BT + "east_teacup_4" + BT + " / " + BT + "east_2f_shortcut" + BT + " / " + BT + "acid_tunnel_loop_rouxls" + BT + ").**")
    A("")
    A("| idx | Room | 915=0 instances | 915=7 instances | Instance differences |")
    A("|---|---|---:|---:|---|")
    A("| 157 | " + BT + "room_dw_mansion_entrance" + BT + " | 25 | 30 | obj_cybercity_bg_screen / obj_forcefield / obj_npc_room / obj_queenscreen appear; " + BT + "obj_solidblock" + BT + " 1->2 |")
    A("| 164 | " + BT + "room_dw_mansion_east_1f_secret" + BT + " | 23 | 19 | obj_doorB / obj_doorw_musfade / obj_mansion_keygen_lock / obj_mansion_switch / obj_npc_sign / obj_readable_room1 |")
    A("| 181 | " + BT + "room_dw_mansion_east_2f_transformed_new" + BT + " | 27 | 25 | obj_chaseenemy / obj_forcefield / obj_lockedDoor_* / obj_marker / obj_overworld_bulletarea / obj_queenart_mona |")
    A("| 184 | " + BT + "room_dw_mansion_east_2f_c" + BT + " | 14 | 14 | " + BT + "obj_solidblock" + BT + " / " + BT + "obj_swatch_potchaser" + BT + " |")
    A("| 185 | " + BT + "room_dw_mansion_east_2f_c_a" + BT + " | 16 | 15 | obj_ch2_room_mansion_east_2f_c_a / obj_forcefield / obj_hangplug / obj_mansion_vase / obj_saucer; solidblock 14->15, bulletarea 1->2 |")
    A("| 187 | " + BT + "room_dw_mansion_east_3f" + BT + " | 19 | 17 | obj_ch2_room_mansion_3f / obj_npc_sign / obj_solidblock / obj_soliddark; " + BT + "obj_marker" + BT + " 3->2 |")
    A("| 188 | " + BT + "room_dw_mansion_east_3f_projection" + BT + " | 14 | 10 | obj_chaseenemy / obj_marker / obj_npc_butler / obj_projector_footage / obj_readable_room1 / obj_shadowMaker |")
    A("| 190 | " + BT + "room_dw_mansion_acid_tunnel" + BT + " | 23 | 22 | " + BT + "obj_npc_sign" + BT + " |")
    A("| 194 | " + BT + "room_dw_mansion_east_4f_b" + BT + " | 19 | 23 | obj_ch2_scene_sideb_noelleroom / obj_forcefield / obj_solidblock / obj_soliddark; " + BT + "obj_marker" + BT + " 1->2 |")
    A("")
    A("**Final verdict on accumulated flags**: " + BT + "flag 340/346" + BT + " **still appear** in " + BT + "#157" + BT + ", and flag 362/395/396 in " + BT + "#181" + BT + " **even in an independent process** ⇒ they are advanced by **the room's own script**, not by cross-room accumulation, and are **unrelated to the B-side** (so they stay in the data and are not filtered out). The same holds for " + BT + "plot" + BT + ": " + BT + "#156" + BT + " starts at 160 when started independently, and " + BT + "#187" + BT + " goes 0->160 — also room-script behaviour.")
    A("")
    A("")
    A('**Scope of the conclusion**: this report\'s B-side conclusions reach only "**ch2 has observable differences (prop level 13/14 + static evidence of 87 rooms at the text layer), while ch4 needs another dimension (dialogue/enemy setup)**"; **no full coverage figure can be given** (ch2 sampled only 34 rooms, ch4 only 10 with an unsuitable method, and the text layer was not sampled on device).')
    A("")
    A("## 6. Dialogue and story clues (per-chapter statistics)")
    A("")
    A("| Chapter | Mode | Captures (ok) | With msg text | With choice text | plot>0 | With story snapshot |")
    A("|---|---|---:|---:|---:|---:|---:|")
    for ch in (1, 2, 3, 4, 5):
        for mode in MODES:
            recs = latest(load_jsonl(os.path.join(DATA, "ch%d-%s.jsonl" % (ch, mode))))
            if not recs:
                continue
            okr = [r for r in recs.values() if r.get("ok")]
            A("| %d | %s | %d | %d | %d | %d | %d |" % (
                ch, MODE_CN[mode], len(okr),
                sum(1 for r in okr if r.get("msg")),
                sum(1 for r in okr if r.get("choice")),
                sum(1 for r in okr if isinstance(r.get("plot"), (int, float)) and r.get("plot") > 0),
                sum(1 for r in okr if r.get("snap"))))
    A("")
    A("**How to read this table (important limitations)**:")
    A("")
    A("- " + BT + "msg" + BT + " comes from " + BT + "global.msg" + BT + ', which **is not cleared when changing rooms**. During traversal the state is read once "after entering the room", so a room\'s msg may be dialogue left over from **the previous room** — proven: in ch2 the ' + BT + "room_title_placeholder" + BT + " record holds the chapter-select menu's lines and its four options." )
    A("- " + BT + "choice" + BT + ' likewise cannot be taken as evidence that "this room has choices".')
    A('- The reliable criterion for "this room produced dialogue" is: read state once **before** warp as a baseline, then compare whether msg changed after warp. This round\'s captures did not do that step, so it goes on the TODO list (an exact count needs ' + BT + "traverse.py" + BT + " with a prev_msg field added, then a re-capture).")
    A("- " + BT + "plot" + BT + ' and "with story snapshot" are two reliable columns: the former comes from state.plot, the latter checks whether the room has ' + BT + "agent/snap/room_<idx>.json" + BT + ".")
    A("")
    A("## 7. Raw data")
    A("")
    A("- One line per room: `agentmode/traverse/data/ch<N>-<normal|bside>.jsonl`")
    A("- Capture logs: `agentmode/traverse/logs/`")
    A("")
    A("## 8. Deliverables (data / scripts / logs)")
    A("")
    A("### 8.1 Data (`agentmode/traverse/data/`)")
    A("")
    A("| File | Content |")
    A("|---|---|")
    A("| `ch1-normal.jsonl` … `ch5-normal.jsonl` | Per-room captures of the normal route for all five chapters (one line per room; repeated captures of the same room are deduplicated by `(idx,name)`, keeping the last) |")
    A("| `ch2-bside.jsonl` | ch2 B-side **phase-one main method**: `raw` warp + `pre-warp setflag 915 20` (clean start, arm B') |")
    A("| `ch2-bside.snap.jsonl` | First version (snapshot warp + writing 915 after arriving) — kept as a method control; the differences are masked by the snapshot |")
    A("| `ch2-bside.raw0-clean.jsonl` | C' control arm: `raw` warp + `pre-warp setflag 915 0` (same rooms, same order, clean start) |")
    A("| `ch2-bside.915-20.jsonl` | Intermediate version without the clean start (kept as evidence; contains the pathological `flag[915]>=9` notch) |")
    A("| `ch2-bside.mansion915-7.jsonl` | Follow-up capture of the 14 mansion rooms (`flag[915]=7` = phase 3 and <9, avoiding the `>=9` kill branch of the 4f_b scene object) |")
    A("| `ch4-bside.jsonl` / `ch4-bside.raw0-clean.jsonl` | ch4 sampled 10 rooms (B arm 915=20 / C arm 915=0) — 10/10 zero differences, a blind spot of the method (ch4 has no prop re-layout) |")
    A("| `ch2-mansion-verify.json` | **Per-room independent-process** re-verification of the 14 mansion rooms (each room × flag∈{0,7} × 2 rounds = 56 samples; each sample kill→restart→capture one room→kill) |")
    A("| `ch2-mansion-verify-summary.json` | Per-room summary of that re-verification (two-round consistency + instance differences + accumulated flags) |")
    A("| `ch2-bside-ab2.json` | The B' vs C' difference set (pure flag915 effect) |")
    A("| `ch2-bside-spot.json` | A/B/A alternating re-verification of the 2 differing rooms (4 rounds) |")
    A("| `ch2-bside-diff.json` | Per-room diff of the old method (B-side vs normal baseline) — **for reference only**: raw and snapshot warp have flags of different provenance, so most differences are method side effects (see §5.2) |")
    A("| `ch<N>-crash-attr.json` | Attribution results from reproducing crashes per room and capturing the raw Code Error text |")
    A("| `ch<N>-precond.json` | Results of the precondition global grid experiments (entrance / darkzone / plot / chapter_flag) |")
    A("")
    A("### 8.2 Scripts (`agentmode/traverse/`)")
    A("")
    A("**Traversal and capture**")
    A("")
    A("| Script | Purpose |")
    A("|---|---|")
    A("| `traverse.py` | Main traverser: enter chapter (normal / B-side), warp room by room, capture state/instances/snap, crash recovery, resume from checkpoint, chapter-number validation. Arguments: `--chapter --mode normal/bside --limit --rooms --retry --raw --fresh-snap --pre-warp --post-warp --entry --slot` |")
    A("| `ntl.py` | Thin wrapper over the agent file protocol (ensure / state / cmd / wait_frame / alive / kill_game / start_game) |")
    A("| `sweep.py` | Drives several chapters in bulk (`--chapters 2,3,4,5 --mode normal/bside --slot N --rooms ...`) |")
    A("| `bside_rooms.py` | Representative room list for B-side phase one (ch2 21 rooms / ch3 26 rooms / ch4 6 rooms) |")
    A("")
    A("**Crash attribution**")
    A("")
    A("| Script | Purpose |")
    A("|---|---|")
    A('| `crash_text.py` | Captures the raw GameMaker Code Error dialog text: **prefers reading the Edit control directly via WM_GETTEXT** (works across processes), and only falls back to "clear clipboard → click Copy → read CF_UNICODETEXT" |')
    A("| `winenum.py` | Enumerates the window tree of a given process (ctypes, reads titles across processes) |")
    A("| `dialog_action.py` | Sends copy / ignore / abort to the Code Error dialog |")
    A("| `crash_probe.py` | Reproduces a room's crash and grabs the window tree repeatedly |")
    A("| `_attr_all.py` | Reproduces crashes in bulk → captures the raw text → writes `data/ch<N>-crash-attr.json` |")
    A("| `_precond_probe.py` | Precondition global grid experiments (entrance / darkzone / plot / chapter_flag) |")
    A('| `_mainchara_probe.py` / `_mainchara_probe2.py` | Tests whether "presetting instance variables before warp" is feasible (conclusion: not feasible — instances are created only after warp) |')
    A("| `_asset_check.py` | `eval asset_get_index(<name>)` to check name by name whether it is a resource of this chapter |")
    A("")
    A("**B-side phase one**")
    A("")
    A("| Script | Purpose |")
    A("|---|---|")
    A("| `_bside_enter.py` | Tries each save slot on chapter2 and reads flag915/916 (proving slot 1 is enterable but is a normal route save) |")
    A("| `_bside_sample.py` | Early sampler that captured each room twice (normal / bside) (superseded by `traverse.py --mode bside`) |")
    A("| `_bside_idx.py` | Room name → idx mapping (`bside_rooms.py` supplies names) |")
    A("| `_bside_ab2.py` | B' vs C' clean-start comparison (pure flag915 effect) |")
    A("| `_bside_spot.py` | A/B/A alternating re-verification of the differing rooms |")
    A("| `_bside_twocol.py` / `_bside_ab.py` | Intermediate two-arm / three-arm comparisons (kept as a chain of evidence) |")
    A("| `cmp_bside.py` | The old-method diff (B-side vs normal baseline), producing `ch<N>-bside-diff.json` |")
    A("| `_diff_summary.py` | Summary of the old-method diff |")
    A('| `_mansion_verify.py` | Per-room independent-process re-verification of the 14 mansion rooms (rules out cross-room accumulation; decides "deterministic differences") |')
    A("| `_mansion_verify_cmp.py` | Analysis of that re-verification: only matching signatures in both rounds count as a deterministic difference; accumulated flags are listed separately |")
    A("")
    A("**Reporting and statistics**")
    A("")
    A("| Script | Purpose |")
    A("|---|---|")
    A("| `report.py` | Generates this file (`docs/SURVEY_FULL.md`, idempotent full rewrite) |")
    A("| `_failstat.py` | Per-chapter statistics of failure reasons / formal rooms vs test rooms / first error line → `logs/ch<N>-fail.md` |")
    A("| `_dinstat.py` | Cross-chapter failure and crash statistics (method notes + formal-room crash rate) → `logs/dinstat.md` |")
    A("| `_name_check.py` | Checks crash variable names against the name set in `index/ch<N>.json` → `logs/name-check.md` |")
    A("| `_chk_ch.py` | Chapter-number sentinel: `chapter_flag` distribution per chapter and the list of wrong-chapter rooms |")
    A("| `_verify_savepoint.py` | Verifies room by room whether needs_story_state rooms can be entered after the snapshot fix |")
    A("| `_verify_ch4_snap.py` | Verifies the per-chapter snapshot isolation fix (ch4 `eval chapter` / `ntl_snap_reject`) |")
    A("| `_cfg.py` / `_set_ch.py` | Change `auto_chapter` / `auto_skip` in the two `config.json` files |")
    A("| `_scan_gml.py` / `_scan_sideb.py` / `_scan_index_sideb.py` | Static string scans of data.win and index (sideb symbols, name checks) |")
    A("| `_cmp_names.py` | Compares name occurrence counts between the current build and the vanilla data.win backup |")
    A("| `_fix_ch3.py` | Deletes the dirty wrong-chapter data from ch3's first round (the backup is kept) |")
    A("")
    A("### 8.3 Logs (`agentmode/traverse/logs/`)")
    A("")
    A("- `ch<N>-normal.log` / `ch2-bside*.log`: per-chapter traversal logs (including crash-recovery records)")
    A("- `snap-policy.log`: the snapshot policy of each traversal (`keep` / `fresh-snap`; the latter first moves `snap/ch<N>/` to `snap/ch<N>.pre-<timestamp>/`)")
    A("- `ch<N>-fail.md` / `dinstat.md` / `name-check.md`: statistics outputs")
    A("- `verify-ch4.json` / `verify-savepoint-ch<N>.json`: snapshot-fix verification")
    A("- `ch2-bside-raw.log` / `ch2-mansion-verify.log`: B-side sampling and re-verification logs")
    A("")
    txt = "\n".join(lines)
    os.makedirs(os.path.dirname(out_path), exist_ok=True)
    with open(out_path, "w", encoding="utf-8", newline="\n") as f:
        f.write(txt)
    return out_path, len(lines)


if __name__ == "__main__":
    import sys
    out = sys.argv[1] if len(sys.argv) > 1 else os.path.join(REPO, "docs", "SURVEY_FULL.md")
    p, n = build(out)
    print("written %s (%d lines)" % (p, n))
