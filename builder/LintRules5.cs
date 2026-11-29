using System.Text.RegularExpressions;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>Lint rule extensions (fifth batch, 2026-09-27) — resources must not be hardcoded by bare index.
///
/// New rules:
///  17. **Sprite indices hardcoded as numeric literals** in api/**/*.gml or live/**/*.gml
///      （draw_sprite(3695, …) / sprite_index = 922 / draw_sprite_ext(3695, …)…）
///      ⇒ switching chapters is guaranteed to break: a sprite index is "an ordinal within this particular data.win" and differs per chapter.
///
///      Real incident (2026-09-27, the user reported "it errored"):
///      api/ntl_modmenu_page_draw.gml hardcoded draw_sprite(3695, 0, _heartXPos, …)
///      (3695 is the **chapter4** heart; the chapter1 heart is 922, see the mapping table in docs/MANAGE.md §11.4)
///      ⇒ in chapter1, opening the Mod settings panel immediately raised a Code Error:
///
///          ERROR in action number 1 / of Draw Event / for object obj_darkcontroller:
///          Trying to draw non-existing sprite.
///          at gml_Script_ntl_modmenu_page_draw
///
///      Fix: asset_get_index("spr_heart") + a sprite_exists guard + a fallback when it cannot be drawn
///      (see api/ntl_heart_sprite.gml). Similar precedent: fonts are also looked up by name
///      (api/ntl_font_big.gml, where the main font index varies with the language).
///
/// Exception: skip the file when it contains the marker ntl:raw-asset-ok.
/// </summary>
public static class LintRules5
{
    private const string Exempt = "ntl:raw-asset-ok";

    private static readonly Regex BlockComment = new(@"/\*.*?\*/", RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex LineComment = new(@"//[^\n]*", RegexOptions.Compiled);
    private static readonly Regex StrLit = new("\"(?:[^\"\\\n]|\\.)*\"", RegexOptions.Compiled);

    /// <summary>At a resource-argument position (the 1st argument) or to the right of a resource property there must be a resource name, not a number.</summary>
    private static readonly Regex SpriteFnCall = new(
        @"\b(draw_sprite|draw_sprite_ext|draw_sprite_part|draw_sprite_part_ext|draw_sprite_stretched|draw_sprite_stretched_ext|draw_sprite_tiled|draw_sprite_tiled_ext|draw_sprite_pos|draw_sprite_general|sprite_get_width|sprite_get_height|sprite_get_number|sprite_get_name|sprite_get_xoffset|sprite_get_yoffset|draw_sprite_support)\s*\(\s*(\d+)\b",
        RegexOptions.Compiled);
    private static readonly Regex SpriteProp = new(
        @"\b(sprite_index|mask_index)\s*=[^=]\s*(\d+)\b",
        RegexOptions.Compiled);

    public static void Run(string neutraledRoot, List<Lint.Issue> issues)
    {
        var dirs = new[] { Path.Combine(neutraledRoot, "api"), Path.Combine(neutraledRoot, "live") };
        var files = new List<string>();
        foreach (var d in dirs) if (Directory.Exists(d)) files.AddRange(Directory.GetFiles(d, "*.gml", SearchOption.AllDirectories));

        foreach (var f in files)
        {
            var raw = File.ReadAllText(f);
            if (raw.Contains(Exempt)) continue;
            var code = StrLit.Replace(BlockComment.Replace(raw, " "), "\"\"");
            code = LineComment.Replace(code, " ");
            var lines = code.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                Match m = SpriteFnCall.Match(lines[i]);
                if (!m.Success) m = SpriteProp.Match(lines[i]);
                if (!m.Success) continue;
                var idx = m.Groups[2].Value;
                issues.Add(new Lint.Issue
                {
                    File = f, Line = i + 1, Rule = L("资源索引写死"), IsError = true,
                    Message = L("把资源索引 '{0}' 直接写在代码里了。\n", idx) +
                              L("        → 精灵索引每个章节都不一样（chapter4 红心 = 3695、chapter1 红心 = 922，见 docs/MANAGE.md §11.4），\n") +
                              L("          换章节运行时必弹 Code Error：\"Trying to draw non-existing sprite.\"\n") +
                              L("        → 修复：asset_get_index(\"spr_xxx\") + sprite_exists 守卫 + 兜底画法（参考 api/ntl_heart_sprite.gml）\n") +
                              L("        → 确实要按索引写时，在文件里加标记 {0}", Exempt)
                });
            }
        }
    }
}
