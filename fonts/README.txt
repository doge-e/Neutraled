Neutraled\fonts\ -- per-file origin and license quick reference
==============================================================
(The origin of every glyph is documented here and in OFL-NOTICE.txt. Neither the repository nor the release
  package contains **any game font bitmap or hanhua font bitmap**; game fonts are generated only on the user's
  machine at deploy time, under <Neutraled>\.tmp\font-native\.)

File                              Contents                                      Glyph source / license
--------------------------------------------------------------
ntl_font_cjk.json                 glyph table: 4974 glyphs / EmSize=12 /        953 non-CJK glyphs = Ark Pixel 12px
                                  LineHeight=18 / Ascender=11 / multi-sheet     (OFL-1.1); the other 4021 = OFL Noto family
ntl_font_cjk_ark12.png 4096x2048  953 glyphs (ASCII/Latin-1/Latin Ext/Greek/Cyrillic/punctuation/    Ark Pixel 12px (12px monospaced, Simplified
                                  symbols; pixel style since 2026-10-02)                            Chinese subset) + ofl\OFL-arkpixel.txt
ntl_font_cjk_o1.png   4096x512    3978 glyphs (main sheet: Latin/punctuation/CJK/full-width)        Noto Sans SC
                                                                                                    + ofl\OFL-notosanssc.txt
ntl_font_cjk_o2.png   64x32       3 glyphs (symbols/emoji fallback)                                 Noto Sans Symbols 2 / Noto Emoji
                                                                                                    + ofl\OFL-notosanssymbols2.txt, OFL-notoemoji.txt
ntl_font_cjk_o3.png   4096x32     23 glyphs (JP/KR fallback)                                        Noto Sans JP / KR
                                                                                                    + ofl\OFL-notosansjp.txt, ofl\OFL-notosanskr.txt
ntl_font_cjk_o4.png   1024x32     17 glyphs (JP/KR fallback, continued)                             same as above
ntl_native_sources.json           deploy-time glyph source declaration (code point ranges +          produces no glyphs; for license/compliance
                                  source kinds, **no bitmaps at all**)                              see section 7 of OFL-NOTICE.txt
OFL-NOTICE.txt                    origin and license notice (per-page origin/upstream URL/          OFL-1.1 compliance document (shipped with
                                  SHA-256/compliance practice + local override notes)               the package)
ofl\OFL-*.txt (6 files)           full text of SIL Open Font License 1.1                            SIL OFL 1.1 (shipped with the package;
                                                                                                    5 Noto + 1 Ark Pixel)

In one sentence: bundled glyphs = OFL Noto + OFL Ark Pixel (redistributable, license texts attached; non-CJK code
points use Ark Pixel to match the game's pixel style); game-native glyphs (8bitoperator JVE and hanhua pixel CJK
glyphs) come only **at deploy time** from the user's local data.win into .tmp\, never into the repository/package.

Glyph vertical alignment (2026-10-02, read before changing the font pack)
--------------------------------------------------------------
Where GameMaker draws a glyph = "line top + ink rows inside the crop box" (model M1, measured on real hardware:
the box's top line is shared by the whole font, and neither SourceHeight nor Offset produces vertical displacement).
The Latin glyphs of the game's built-in fnt_main have their ink bottom on row 12, so the glyphs in this pack must
land on the same row as well:

  non-descender glyphs (A a H Ä ä ß é ñ, plus one CJK glyph)   ink bottom = row 12
  descender glyphs (g y p ç j)                                  ink bottom = row 14

Pitfall we hit: the old pack rendered with ImageMagick label:, which put the ink bottom on row 9 => accented
letters (ä ü ß é ñ ç) sat 3 px higher on screen than ASCII on the same line (users reported "the fixed letters are
shifted upward"). On 2026-10-02 all 953 Ark glyphs were moved down 3 rows (ark12 page: 691,283 B to 44,872 B).

Post-change verification (both must pass):
  1) artifact level: ntl-gui.exe --font-probe <chapter data.win> <output dir>  => ä/ü/ß ink bottom = 12, ç = 14, A = 12
  2) real-hardware level: console log line "MIX Aa ÄÖÜäöüßéñçÇ <two CJK glyphs> HHH", then measure the ink bottom glyph by glyph in a screenshot (ASCII and non-descender accented letters must be equal)
Fix/verification script: tools/font-align-fix.py (--apply applies the fix; with no arguments it only prints a histogram)
Disabled mod directory and glyph cache (2026-11-19)
--------------------------------------------------------------
When mods is renamed (mods.off / mods-off / mods.disabled ..., for a clean baseline), deployment still looks in
those directories for the baseline mod (hanhua by default) and copies the hanhua pixel glyphs out of
<chapter>/ref/data.win -- otherwise CJK can only fall back to the bundled OFL Noto (Microsoft YaHei look; users
reported "Chinese turned into YaHei").
The copied glyph pages are also mirrored to Neutraled/cache/font-native/<chapter>/ (already in .gitignore, never
enters the repository or the release package); even if mods.off is later deleted entirely, deployment still uses
the hanhua glyphs copied last time (re-copied only when the cache is older than the source data.win).
Verification: --font-native --chapter chapterN --font-source base-mod  => the log should show "[cache] base-mod glyphs"
and "local glyph override: ... cjk<-base-mod (replaced N, fell back to OFL M)".

Glyph page images must be copied again on a cache hit (fixed 2026-11-19, read before changing FontNative)
--------------------------------------------------------------
The glyph page ntl_native_base_mod_page.png lives in cache/font-native/<chapter>/ on a **cache hit**, but the
write-out phase of Build() only copies png files from .tmp/font-native-src/<chapter>/** -- empty on a cache hit.
Consequence: the merge directory had only ntl_font_cjk.json and no page image, so FontImport's
"if (!File.Exists(sp)) continue;" silently skipped all glyphs referencing that page (measured 4974 -> 1511),
the root self-check (f) dropped to 26.3% and deployment aborted.
Fix: NativeTable records SheetPath, and the write-out phase copies the page image into outDir based on it.
Verification: the deployment log line "font: ntl_font_cjk N glyphs, texture page WxH" should be >=4000 (everything
outside ch1 should be 4974).

