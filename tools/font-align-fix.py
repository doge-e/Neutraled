# -*- coding: utf-8 -*-
"""Shift the ink of the Ark glyphs down inside their crop blocks so their baseline matches the game own fnt_main (8bitoperator JVE).

Background (evidence gathered 2026-10-02): during deployment FontNative overwrites the fnt_main glyphs of the local data.win into the font pack copy
(latin range 0x20-0x7E + 0xA0-0x17F): every code point the game font has uses the game glyph; those the game font lacks
(ä ü ß ç é ñ ā … and other accented Latin-1/Ext-A characters) keep the glyphs we rendered with Ark -- and the Ark glyphs
were rendered back then by ImageMagick label:, with the ink bottom on row 9 of the crop block, while the game own latin glyphs put the ink bottom on row 12
(M1: screen row = row top + ink row inside the block) => 3 px too high on screen, which is what the user called "the fixed characters are shifted up".

Approach: shift the whole block down by N rows (N is measured from the median ink-bottom difference between the local glyphs and the pack glyphs, default 3),
and the crop block height only ever grows (M1 proves SH causes no vertical displacement, so this is safe).
"""
import json, os, shutil, statistics, sys, collections
from PIL import Image

ROOT = os.path.abspath(os.path.join(os.path.dirname(os.path.abspath(__file__)), ".."))
FONTS = os.environ.get("NTL_FONTS", os.path.join(ROOT, "fonts"))
PACK = os.path.join(FONTS, "ntl_font_cjk.json")
ARK = "ntl_font_cjk_ark12.png"
NATIVE = os.environ.get("NTL_NATIVE_DIR", os.path.join(ROOT, ".tmp", "font-native-src", "root", "game"))
NAT_JSON = os.path.join(NATIVE, "ntl_native_game.json")
NAT_PNG = os.path.join(NATIVE, "ntl_native_game_page.png")
BACKUP = os.environ.get("NTL_ALIGN_BACKUP", os.path.join(ROOT, ".tmp", "pack-backup-align"))
SHEET_W, SHEET_H = 4096, 2048
APPLY = "--apply" in sys.argv

def ink(al, x, y, w, h):
    bb = al.crop((x, y, x + w, y + h)).getbbox()
    return bb  # (l,t,r,b) relative to the crop block; None = empty

pk = json.load(open(PACK, encoding="utf-8"))
gl = [g for g in pk["Glyphs"] if g["Sheet"] == ARK]
sheet = Image.open(os.path.join(FONTS, ARK)).convert("RGBA")
al = sheet.split()[3]
print("Ark glyphs: %d, sheet %s" % (len(gl), sheet.size))

old = {}
hist_old = collections.Counter()
for g in gl:
    bb = ink(al, g["SX"], g["SY"], g["SW"], g["SH"])
    old[g["Char"]] = bb
    if bb: hist_old[bb[3] - 1] += 1
print("Old ink-bottom histogram (row:glyph count):", dict(sorted(hist_old.items())))

# ---- Native (game-provided) glyph ink bottom ----
nat = {}
if os.path.exists(NAT_JSON) and os.path.exists(NAT_PNG):
    nj = json.load(open(NAT_JSON, encoding="utf-8"))
    nal = Image.open(NAT_PNG).convert("RGBA").split()[3]
    for g in nj["Glyphs"]:
        bb = ink(nal, g["SX"], g["SY"], g["SW"], g["SH"])
        if bb: nat[g["Char"]] = bb
    shared = sorted(set(nat) & {g["Char"] for g in gl if old[g["Char"]]})
    deltas = collections.Counter()
    for cp in shared:
        deltas[(nat[cp][3] - 1) - (old[cp][3] - 1)] += 1
    print("Local glyphs: %d, shared with this pack: %d; required shift histogram:" % (len(nat), len(shared)))
    for k, v in sorted(deltas.items()):
        print("   shift %+d rows: %d glyphs" % (k, v))
    need = statistics.median([(nat[cp][3] - 1) - (old[cp][3] - 1) for cp in shared])
    print("measured median shift = %s" % need)
else:
    need = 3
    print("!! local glyph source not found, using the default shift of 3 rows")

SHIFT = int(round(need))
SAMPLE = [0x41, 0x61, 0x67, 0x79, 0xE4, 0xFC, 0xDF, 0xE7, 0xC4, 0xE9, 0xF1, 0xAB, 0xA9, 0xB2, 0x3B1, 0x434, 0x2192]
print("Samples (code point, old ink row -> new ink row / local row):")
for cp in SAMPLE:
    g = next((q for q in gl if q["Char"] == cp), None)
    if not g: print("   U+%04X not in the pack" % cp); continue
    bb = old[cp]
    if not bb: print("   U+%04X empty glyph" % cp); continue
    nt = "" if cp not in nat else " local bottom=%d" % (nat[cp][3] - 1)
    print("   U+%04X %-3s old %d..%d -> new %d..%d%s" % (cp, chr(cp), bb[1], bb[3] - 1, bb[1] + SHIFT, bb[3] - 1 + SHIFT, nt))

if not APPLY:
    print("(no --apply, report only)")
    sys.exit(0)

# ---------- Backup ----------
os.makedirs(BACKUP, exist_ok=True)
for f in ["ntl_font_cjk.json", ARK]:
    dst = os.path.join(BACKUP, f)
    if not os.path.exists(dst): shutil.copy2(os.path.join(FONTS, f), dst)
print("backup ->", BACKUP)

# ---------- Rebuild page ----------
new = Image.new("RGBA", (SHEET_W, SHEET_H), (0, 0, 0, 0))
cx = 0; cy = 0; rowH = 0
moved = 0; grew = 0
for g in gl:
    bb = old[g["Char"]]
    w = g["SW"]; sh_old = g["SH"]
    if bb is None:                       # Empty glyph (e.g. space): copy as-is
        crop = sheet.crop((g["SX"], g["SY"], g["SX"] + w, g["SY"] + sh_old))
        h = sh_old
    else:
        it, ib = bb[1], bb[3] - 1        # Ink row (within the block)
        need_h = ib + SHIFT + 1          # Row where the ink bottom lands after shifting + 1
        h = max(sh_old, need_h)
        if h > sh_old: grew += 1
        crop = Image.new("RGBA", (w, h), (0, 0, 0, 0))
        piece = sheet.crop((g["SX"] + bb[0], g["SY"] + it, g["SX"] + bb[2], g["SY"] + ib + 1))
        crop.paste(piece, (bb[0], it + SHIFT))
        moved += 1
    if cx + w > SHEET_W:
        cx = 0; cy += rowH + 1; rowH = 0
    if cy + h > SHEET_H:
        raise SystemExit("page does not fit: cy=%d h=%d" % (cy, h))
    new.paste(crop, (cx, cy))
    g["SX"] = cx; g["SY"] = cy; g["SW"] = w; g["SH"] = h
    cx += w + 1
    if h > rowH: rowH = h
print("repack done: moved %d, grew %d, used height %d rows" % (moved, grew, cy + rowH))

new.save(os.path.join(FONTS, ARK), optimize=True)
json.dump(pk, open(PACK, "w", encoding="utf-8"), ensure_ascii=False, separators=(",", ":"))
print("wrote back %s + %s (%d bytes)" % (PACK, ARK, os.path.getsize(os.path.join(FONTS, ARK))))

# ---------- Self-check ----------
chk = Image.open(os.path.join(FONTS, ARK)).convert("RGBA").split()[3]
bad = []
hist_new = collections.Counter()
gl2 = [g for g in json.load(open(PACK, encoding="utf-8"))["Glyphs"] if g["Sheet"] == ARK]
for g in gl2:
    bb = ink(chk, g["SX"], g["SY"], g["SW"], g["SH"])
    if bb is None: continue
    hist_new[bb[3] - 1] += 1
    o = old.get(g["Char"])
    if o is None: bad.append((g["Char"], "no old record")); continue
    if (bb[3] - 1) != (o[3] - 1) + SHIFT: bad.append((g["Char"], "bottom %d should be %d" % (bb[3] - 1, o[3] - 1 + SHIFT)))
    if bb[0] != o[0] or bb[1] != o[1] + SHIFT: bad.append((g["Char"], "left/top row mismatch"))
print("self-check: new ink-bottom histogram", dict(sorted(hist_new.items())))
print("self-check: %d anomalies %s" % (len(bad), bad[:8]))
