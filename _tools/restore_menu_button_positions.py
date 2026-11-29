#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
restore_menu_button_positions.py  (Neutraled _tools)

Background
----
The PERCENTAGE(Color Filter) mod's source-level diff layer (pctobj), to make room for the "Color Filter" button,
changed the three buttons at the bottom of the save screen from fixed official coordinates to a "right-aligned cluster":

    menu_chapter_x = 204;
    if ((menu_chapter_x + menu_chapter_w) > menu_right_max)
    {
        menu_chapter_x = menu_right_max - menu_chapter_w;
    }
    menu_erase_x = menu_chapter_x - menu_row_pad - menu_erase_w;
    menu_copy_x = menu_erase_x - menu_row_pad - menu_copy_w;

So "Copy" gets pushed to the right (54 -> ~138 under the CJK font), and the user reports "the Copy button on the save screen should go back to where it was".

The Color Filter button has already been removed by _tools/strip_color_filter_button.py, so this recalculation is no longer needed:
after deleting it, menu_copy_x / menu_erase_x / menu_chapter_x keep their initialized values
    54 / 140 / 204  (exactly matching draw_text_shadow(54/140/204, 190, ...) in the official data.win)

Usage
----
    python restore_menu_button_positions.py            # dry-run (default, report only)
    python restore_menu_button_positions.py --apply    # actually write back

Idempotent: files already processed are reported as "already restored" and are not changed again.
Safety checks: after deletion verify (a) brace balance unchanged (b) no residue of
    "menu_erase_x = menu_chapter_x" / "menu_copy_x = menu_erase_x"
Otherwise the file is refused.
"""

import os
import re
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))  # Neutraled\
PATCH_REL = os.path.join("mods", "pctobj", "probe", "chapter%d", "patches",
                         "gml_Object_DEVICE_MENU_Draw_0.gml")

MARK = ("// [Neutraled] official button positions restored (copy 54 / erase 140 / chapter select 204):"
        "this right-shift derivation is no longer needed after the Color Filter button was removed (_tools/restore_menu_button_positions.py)")

# Block to delete (tolerates indent differences; dots use \. with no special chars, parentheses are escaped directly)
BLOCK_RE = re.compile(
    r"(?m)^([ \t]*)menu_chapter_x = 204;[ \t]*\r?\n"
    r"[ \t]*if \(\(menu_chapter_x \+ menu_chapter_w\) > menu_right_max\)[ \t]*\r?\n"
    r"[ \t]*\{[ \t]*\r?\n"
    r"[ \t]*menu_chapter_x = menu_right_max - menu_chapter_w;[ \t]*\r?\n"
    r"[ \t]*\}[ \t]*\r?\n"
    r"[ \t]*menu_erase_x = menu_chapter_x - menu_row_pad - menu_erase_w;[ \t]*\r?\n"
    r"[ \t]*menu_copy_x = menu_erase_x - menu_row_pad - menu_copy_w;[ \t]*\r?\n"
)

RESIDUAL_A = "menu_erase_x = menu_chapter_x"
RESIDUAL_B = "menu_copy_x = menu_erase_x"


def brace_balance(txt):
    return txt.count("{") - txt.count("}")


def process(path, apply):
    if not os.path.isfile(path):
        return ("MISSING", "file does not exist")
    with open(path, "r", encoding="utf-8", newline="") as f:
        src = f.read()
    if MARK in src:
        return ("ALREADY", "already restored (marker present)")
    m = BLOCK_RE.search(src)
    if not m:
        return ("NOMATCH", "recalculation block not found (structure may have changed, check manually)")
    indent = m.group(1)
    repl = indent + MARK + ("\r\n" if "\r\n" in src else "\n")
    out = src[:m.start()] + repl + src[m.end():]

    # checks
    if brace_balance(out) != brace_balance(src):
        return ("REJECT", "braces unbalanced (%d -> %d)" % (brace_balance(src), brace_balance(out)))
    if RESIDUAL_A in out or RESIDUAL_B in out:
        return ("REJECT", "recalculation assignments still present")
    # the three initialization constants must still be present
    missing = [v for v in ("var menu_copy_x = 54;", "var menu_erase_x = 140;", "var menu_chapter_x = 204;")
               if v not in out]
    if missing:
        return ("REJECT", "initialization constants missing: %s" % ", ".join(missing))
    if not apply:
        return ("WOULD", "would delete the %d-line recalculation block -> restore 54/140/204" % (m.group(0).count("\n")))
    with open(path, "w", encoding="utf-8", newline="") as f:
        f.write(out)
    return ("WROTE", "deleted the recalculation block -> restored 54/140/204")


def main():
    apply = "--apply" in sys.argv
    print("Neutraled _tools/restore_menu_button_positions.py  (%s)" % ("APPLY" if apply else "DRY-RUN"))
    print("project root: %s" % ROOT)
    bad = 0
    for n in range(1, 6):
        path = os.path.join(ROOT, PATCH_REL % n)
        status, detail = process(path, apply)
        flag = "OK " if status in ("WROTE", "WOULD", "ALREADY") else "!! "
        if status in ("MISSING", "NOMATCH", "REJECT"):
            bad += 1
        print("  %schapter%d: [%s] %s" % (flag, n, status, detail))
    print("result: %s" % ("problems found, not all processed" if bad else "all 5 chapters ready"))


if __name__ == "__main__":
    main()
