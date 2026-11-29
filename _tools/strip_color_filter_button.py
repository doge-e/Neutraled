# -*- coding: utf-8 -*-
"""Remove the "Color Filter" button from the pct layer (percentage / color) save-menu patch.

Why this script is needed:
  The pctobj layer overwrites official objects wholesale with the decompiled DEVICE_MENU_Draw_0 / DEVICE_MENU_Step_0 scripts,
  so the save menu of chapters 1-5 gains a "Color Filter" row added by pct itself (in Japanese: カラーフィルター),
  and coordinate 8 is pushed into the navigation ring. The user requires this row **not to exist**, so here we:
    * Draw: blank out the CF text / width / squeeze-layout section (menu returns to the official layout), make the draw point output an empty string,
            and make the == 8 heart-beat branch used for navigation unreachable;
    * Step: remove coordinate 8 from the non-console (normal build) navigation and confirm key, and retarget the non-console side to
            visible rows (3/5/7/9), while **keeping** the global.is_console set (8 = quit program, ossafe_game_end).
  Kept: pct's title tagline (scr_cf_draw_device_tagline), shader, obj_colorfiltermenu itself,
        and all scr_cf_* scripts (only their entry is unreachable now; pct's color filter machinery still loads with the layer).

Two variants:
  * ch1: MENUCOORD[0], == 8 always means CF;
  * ch2-5: MENUCOORD[M], with separate !global.is_console (8 = CF) / global.is_console (8 = quit program) sets.

Usage:
  python strip_color_filter_button.py            # report only (dry-run)
  python strip_color_filter_button.py --apply    # actually write back
  echo --diff                                     # also print the changed hunks (before/after)
Re-run once after re-extracting the layer (--layer-from-base); this script is idempotent.
"""
import os, re, sys, io

ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..")
PROBE = os.path.join(ROOT, "mods", "pctobj", "probe")
MARK = "// [Neutraled] Color Filter button removed (_tools/strip_color_filter_button.py)"
# Legacy marker written by earlier builds (Chinese). Kept as an escape sequence so this source stays ASCII
# while still recognising mods stripped by an older run.
LEGACY_MARK = "// [Neutraled] Color Filter \u6309\u94ae\u5df2\u79fb\u9664\uff08_tools/strip_color_filter_button.py\uff09"
APPLY = "--apply" in sys.argv
DIFF = "--diff" in sys.argv

def strip_literals(s):
    """Remove string literals so braces inside them do not disturb the count."""
    return re.sub(r'"(?:[^"\\]|\\.)*"', '""', s)

def brace_delta(s):
    t = strip_literals(s)
    return t.count("{") - t.count("}")

def find_enclosing_block(lines, anchor_i, header):
    """Find the line with header (e.g. 'if (!global.is_console)') going up from anchor_i, then balance braces to find the block end."""
    for i in range(anchor_i, -1, -1):
        if lines[i].strip() == header and i + 1 < len(lines) and lines[i + 1].strip() == "{":
            depth = 0
            for j in range(i + 1, len(lines)):
                depth += brace_delta(lines[j])
                if depth == 0:
                    return (i + 1, j)   # brace line, brace line
    return None

def print_hunks(old_txt, new_txt):
    a, b = old_txt.split("\n"), new_txt.split("\n")
    idx = [i for i in range(max(len(a), len(b)))
           if (a[i] if i < len(a) else None) != (b[i] if i < len(b) else None)]
    if not idx:
        return
    groups, cur = [], [idx[0]]
    for i in idx[1:]:
        if i - cur[-1] <= 4:
            cur.append(i)
        else:
            groups.append(cur); cur = [i]
    groups.append(cur)
    print("    changed hunks: %d" % len(groups))
    for g in groups:
        lo, hi = max(0, g[0] - 2), min(len(a), g[-1] + 3)
        for i in range(lo, hi):
            mark = "  -" if i in g else "   "
            if i < len(a):
                print("      %s %4d| %s" % (mark, i + 1, a[i]))
        for i in range(lo, hi):
            if i in g and i < len(b):
                print("      + %4d| %s" % (i + 1, b[i]))

def apply_ops(path, ops, extra_checks=None):
    txt = io.open(path, encoding="utf-8", errors="replace").read()
    lines = txt.split("\n")
    before_bal = sum(brace_delta(l) for l in lines)
    report = []
    for name, fn in ops:
        lines, msg = fn(lines)
        report.append("    %-34s %s" % (name, msg))
    out = "\n".join(lines)
    after_bal = sum(brace_delta(l) for l in out.split("\n"))
    if before_bal != after_bal:
        report.append("    !! brace balance broken: %d -> %d (refusing to write)" % (before_bal, after_bal))
        return False, report, txt
    if extra_checks:
        for name, fn in extra_checks:
            ok, msg = fn(out)
            report.append("    %-34s %s" % (name, msg))
            if not ok:
                return False, report, txt
    if APPLY and out != txt:
        io.open(path, "w", encoding="utf-8", newline="").write(out)
    return (out != txt), report, out

# ---------------- Draw ----------------
def draw_ops(already, mstyle):
    def op_blank_layout(lines):
        if already:
            return lines, "already removed, skipping"
        anchor = next((i for i, l in enumerate(lines) if 'menu_cf_text = "Color Filter";' in l), None)
        if anchor is None:
            return lines, "Color Filter layout block not found (skipping)"
        blk = find_enclosing_block(lines, anchor, "if (!global.is_console)")
        if blk is None:
            return lines, "!! could not find the enclosing if (!global.is_console) block"
        o, c = blk
        body = "\n".join(lines[o + 1:c])
        for need in ["Color Filter", "menu_cf_w", "menu_left_min", "menu_chapter_x"]:
            if need not in body:
                return lines, "!! block does not contain '%s', refusing to modify" % need
        indent = re.match(r"[ \t]*", lines[o]).group(0) + "    "
        lines = lines[:o + 1] + [indent + MARK] + lines[c:]
        return lines, "blanked the CF layout block (%d lines -> 1 comment)" % (c - o - 1)

    def op_blank_draw(lines):
        if already:
            return lines, "already removed, skipping"
        hit = [i for i, l in enumerate(lines) if "draw_text_shadow(menu_cf_x, 190, menu_cf_text);" in l]
        if len(hit) != 1:
            return lines, "!! draw point appears %d times (expected 1)" % len(hit)
        i = hit[0]
        lines[i] = lines[i].replace('menu_cf_text);', '"");  ' + MARK)
        return lines, "draw point now outputs an empty string"

    def op_dead_heart(lines):
        if mstyle:
            want = "if (MENUCOORD[MENU_NO] == 8 && !global.is_console)"
            hit = [i for i, l in enumerate(lines) if l.strip() == want]
            for i in hit:
                lines[i] = lines[i].replace(want, "if (MENUCOORD[MENU_NO] == -1)")
            return lines, "CF heart-beat branch == 8 -> == -1 (%d places, console heart-beat kept)" % len(hit)
        hit = [i for i, l in enumerate(lines) if l.strip() == "if (MENUCOORD[MENU_NO] == 8)"]
        if not hit:
            return lines, "heart-beat branch already unreachable / absent"
        for i in hit:
            lines[i] = lines[i].replace("== 8)", "== -1)")
        return lines, "heart-beat branch condition == 8 -> == -1 (%d places)" % len(hit)

    return [("blank CF layout block", op_blank_layout), ("CF draw point", op_blank_draw), ("heart-beat branch", op_dead_heart)]

def draw_checks(mstyle):
    def c1(out):
        n = out.count('"Color Filter"') + out.count("カラーフィルター")
        return (n == 0), "residual CF text literals: %d" % n
    if mstyle:
        def c2(out):
            bad = out.count("MENUCOORD[MENU_NO] == 8 && !global.is_console")
            keep = out.count("MENUCOORD[MENU_NO] == 8 && global.is_console")
            return (bad == 0 and keep == 1), "CF heart-beat residual %d (should be 0) / console heart-beat %d (should be 1)" % (bad, keep)
    else:
        def c2(out):
            n = out.count("MENUCOORD[MENU_NO] == 8")
            return (n == 0), "residual MENUCOORD[MENU_NO] == 8: %d" % n
    return [("check CF literals", c1), ("check heart-beat == 8", c2)]

# ---------------- Step: ch1 (MENUCOORD[0]) ----------------
S_OPS = [
    ("down: 3||8 -> 3",
     r"else if \(MENUCOORD\[0\] == 3 \|\| MENUCOORD\[0\] == 8\)",
     "else if (MENUCOORD[0] == 3)"),
     ("up: remove || 8",
     r"else if \(MENUCOORD\[0\] == 3 \|\| MENUCOORD\[0\] == 4 \|\| MENUCOORD\[0\] == 5 \|\| MENUCOORD\[0\] == 8\)",
     "else if (MENUCOORD[0] == 3 || MENUCOORD[0] == 4 || MENUCOORD[0] == 5)"),
     ("right: delete the 8->3 branch",
     r"if \(MENUCOORD\[0\] == 8\)\s*\{\s*MOVENOISE = 1;\s*MENUCOORD\[0\] = 3;\s*\}\s*else if \(MENUCOORD\[0\] >= 3 && MENUCOORD\[0\] < 5\)",
     "if (MENUCOORD[0] >= 3 && MENUCOORD[0] < 5)"),
     ("right: 5 -> 3 (no longer enters CF)",
     r"if \(!global\.is_console\)\s*\{\s*MENUCOORD\[0\] = 8;\s*\}\s*else\s*\{\s*MENUCOORD\[0\] = 3;\s*\}",
     "MENUCOORD[0] = 3;"),
     ("left: 3 -> 5 (no longer enters CF)",
     r"if \(!global\.is_console\)\s*\{\s*MENUCOORD\[0\] = 8;\s*\}\s*else\s*\{\s*MENUCOORD\[0\] -= 1;\s*if \(MENUCOORD\[0\] < 3\)\s*\{\s*MENUCOORD\[0\] = 5;\s*\}\s*\}",
     "MENUCOORD[0] -= 1;\n                if (MENUCOORD[0] < 3)\n                {\n                    MENUCOORD[0] = 5;\n                }"),
     ("left: 6 -> 7 (no longer enters CF)",
     r"if \(!global\.is_console\)\s*\{\s*MENUCOORD\[0\] = 8;\s*\}\s*else\s*\{\s*MENUCOORD\[0\] = 7;\s*\}",
     "MENUCOORD[0] = 7;"),
     ("left: dead branch == 8 -> == -1",
     r"else if \(MENUCOORD\[0\] == 8\)\s*\{\s*MOVENOISE = 1;\s*MENUCOORD\[0\] = 5;\s*\}",
     "else if (MENUCOORD[0] == -1)\n        {\n            MOVENOISE = 1;\n            MENUCOORD[0] = 5;\n        }"),
     ("console guard: remove || 8",
     r"if \(MENUCOORD\[0\] == 7 \|\| MENUCOORD\[0\] == 8\)",
     "if (MENUCOORD[0] == 7)"),
     ("confirm key: 8 branch unreachable",
     r"if \(MENUCOORD\[0\] == 8\)(\s*\{\s*ONEBUFFER = 2;)",
     r"if (MENUCOORD[0] == -1)\1"),
]

def step_editor():
    def fn(lines):
        txt = "\n".join(lines)
        msgs = []
        for name, pat, rep in S_OPS:
            rx = re.compile(pat)
            n = len(rx.findall(txt))
            if n == 0:
                msgs.append("%-26s 0 times (already handled or different structure)" % name)
                continue
            if n > 1:
                msgs.append("!! %-24s matched %d times (expected 1)" % (name, n))
                continue
            txt = rx.sub(lambda m: m.expand(rep) if "\\1" in rep else rep, txt, count=1)
            msgs.append("%-26s ok" % name)
        return txt.split("\n"), "; ".join(msgs)
    return [("Step navigation rewrite", fn)]

def step_checks():
    def c1(out):
        n = out.count("MENUCOORD[0] == 8") + len(re.findall(r"MENUCOORD\[0\] = 8;", out))
        return (n == 0), "residual coord 8: %d" % n
    return [("check coord 8", c1)]

# ---------------- Step: ch2-5 (MENUCOORD[M], dual mode) ----------------
def kill_line(stripped_from, stripped_to):
    """Change a whole condition line to unreachable (keeping indentation); applied to every hit."""
    def fn(lines):
        hit = [i for i, l in enumerate(lines) if l.strip() == stripped_from]
        for i in hit:
            lines[i] = lines[i].replace(stripped_from, stripped_to)
        return lines, "%-30s %d places" % ("unreachable: " + stripped_from[:26], len(hit))
    return fn

M_OPS = [
    # 1) non-console "8 -> ..." branches: coordinate 8 no longer exists, so the whole branch is unreachable
    ("down: non-console 8->6 unreachable", kill_line(
        "else if (!global.is_console && MENUCOORD[M] == 8)",
        "else if (MENUCOORD[M] == -1)")),
    ("right: non-console 8->3 unreachable", kill_line(
        "if (!global.is_console && MENUCOORD[M] == 8)",
        "if (MENUCOORD[M] == -1)")),
    ("left: non-console 8->3 unreachable", kill_line(
        "else if (!global.is_console && MENUCOORD[M] == 8)",
        "else if (MENUCOORD[M] == -1)")),
    ("left: non-console 8->3 unreachable (inverted form)", kill_line(
        "else if (MENUCOORD[M] == 8 && !global.is_console)",
        "else if (MENUCOORD[M] == -1)")),
    ("down: 8->9 branch unreachable", kill_line(
        "else if (MENUCOORD[M] == 8 && !global.is_console && CANQUIT == 1)",
        "else if (MENUCOORD[M] == -1)")),
    ("right: 8->9 branch unreachable", kill_line(
        "else if (!global.is_console && MENUCOORD[M] == 8 && CANQUIT == 1)",
        "else if (MENUCOORD[M] == -1)")),
    ("confirm key: opening CF with 8 unreachable", kill_line(
        "if (MENUCOORD[M] == 8 && !global.is_console)",
        "if (MENUCOORD[M] == -1)")),
    # 2) remove 8 from the multi-condition up branch
    ("up: condition without || 8", kill_line(
        "else if (MENUCOORD[M] == 3 || MENUCOORD[M] == 4 || MENUCOORD[M] == 5 || MENUCOORD[M] == 7 || (!global.is_console && MENUCOORD[M] == 8))",
        "else if (MENUCOORD[M] == 3 || MENUCOORD[M] == 4 || MENUCOORD[M] == 5 || MENUCOORD[M] == 7)")),
]

def m_editor():
    """ch2-5: regex-rewrite the remaining non-console targets (keep the global.is_console set)."""
    def fn(lines):
        txt = "\n".join(lines)
        msgs = []
        for name, pat, rep in M_REGEX_OPS:
            rx = re.compile(pat)
            n = len(rx.findall(txt))
            if n == 0:
                msgs.append("%-26s 0 times (already handled or different structure)" % name)
                continue
            txt = rx.sub(lambda m: m.expand(rep), txt)
            msgs.append("%-26s ok x%d" % (name, n))
        return txt.split("\n"), "; ".join(msgs)
    return [("Step target rewrite", fn)]

# Every regex captures the base indentation with (?m)^([ \t]*) and restores it with \1 in the replacement (the rest steps by 4 spaces)
M_REGEX_OPS = [
    ("down: 7 -> 9 (non-console)",
     r"(?m)^([ \t]*)else if \(MENUCOORD\[M\] == 7\)\s*\n\1\{\s*\n\1    if \(!global\.is_console\)\s*\n\1    \{\s*\n\1        MENUCOORD\[M\] = 8;[ \t]*\n",
     r"\1else if (MENUCOORD[M] == 7)\n\1{\n\1    if (!global.is_console)\n\1    {\n\1        if (CANQUIT == 1)\n\1        {\n\1            MENUCOORD[M] = 9;\n\1        }\n"),
    ("right/left: 6 -> 7 (non-console)",
     r"(?m)^([ \t]*)else if \(MENUCOORD\[M\] == 6\)\s*\n\1\{\s*\n\1    if \(!global\.is_console\)\s*\n\1    \{\s*\n\1        MENUCOORD\[M\] = 8;",
     r"\1else if (MENUCOORD[M] == 6)\n\1{\n\1    if (!global.is_console)\n\1    {\n\1        MENUCOORD[M] = 7;"),
    ("left: 3 -> 5 (non-console)",
     r"(?m)^([ \t]*)if \(MENUCOORD\[M\] == 3\)\s*\n\1\{\s*\n\1    MOVENOISE = 1;\s*\n\1    if \(!global\.is_console\)\s*\n\1    \{\s*\n\1        MENUCOORD\[M\] = 8;",
     r"\1if (MENUCOORD[M] == 3)\n\1{\n\1    MOVENOISE = 1;\n\1    if (!global.is_console)\n\1    {\n\1        MENUCOORD[M] = 5;"),
    ("up/left: 9 -> 7 (non-console)",
     r"(?m)^([ \t]*)else if \(MENUCOORD\[M\] == 9\)\s*\n\1\{\s*\n\1    MENUCOORD\[M\] = 8;[ \t]*\n\1\}",
     r"\1else if (MENUCOORD[M] == 9)\n\1{\n\1    if (!global.is_console)\n\1    {\n\1        MENUCOORD[M] = 7;\n\1    }\n\1    else\n\1    {\n\1        MENUCOORD[M] = 8;\n\1    }\n\1}"),
]

def m_checks():
    def c1(out):
        hits = [i + 1 for i, l in enumerate(out.split("\n"))
                if "!global.is_console" in l and "== 8" in l]
        n = len(re.findall(r"if \(!global\.is_console\)\s*\n\s*\{\s*\n\s*MENUCOORD\[M\] = 8;", out))
        msg = "non-console residual == 8: %d (should be 0" % len(hits)
        if hits:
            msg += ", lines %s" % ",".join(str(x) for x in hits[:12])
        msg += ") / non-console assignments of 8: %d (should be 0)" % n
        return (not hits and n == 0), msg
    def c2(out):
        ok = ("ossafe_game_end()" in out) and ("game_end();" in out) and out.count("MENUCOORD[M] = 8;") >= 1
        return ok, "console quit path intact: %s (remaining assignments of 8: %d)" % (ok, out.count("MENUCOORD[M] = 8;"))
    return [("check coord 8 (non-console)", c1), ("check console path", c2)]

def main():
    print("mode: %s%s" % ("APPLY (write back)" if APPLY else "dry-run (report only)", " + diff" if DIFF else ""))
    total = 0
    for ch in range(1, 6):
        d = os.path.join(PROBE, "chapter%d" % ch, "patches")
        for kind in ("Draw_0", "Step_0"):
            p = os.path.join(d, "gml_Object_DEVICE_MENU_%s.gml" % kind)
            if not os.path.exists(p):
                print("!! missing file %s" % p); continue
            txt = io.open(p, encoding="utf-8", errors="replace").read()
            already = (MARK in txt) or (LEGACY_MARK in txt)
            if kind == "Draw_0":
                mstyle = "MENUCOORD[MENU_NO] == 8 && " in txt
                changed, rep, out = apply_ops(p, draw_ops(already, mstyle), draw_checks(mstyle))
                tag = "M" if mstyle else "0"
            else:
                mstyle = "MENUCOORD[M]" in txt
                if mstyle:
                    ops = [(n, f) for n, f in M_OPS] + m_editor()
                    changed, rep, out = apply_ops(p, ops, m_checks())
                else:
                    changed, rep, out = apply_ops(p, step_editor(), step_checks())
                tag = "M" if mstyle else "0"
            print("chapter%d %s [%s] %s" % (ch, kind, tag, "(changed)" if changed else "(no change / refused)"))
            for r in rep:
                print(r)
            if DIFF and changed:
                print_hunks(txt, out)
            total += 1 if changed else 0
    print("done: %d files%s" % (total, " written back" if APPLY else " need changes (not written, add --apply)"))

main()
